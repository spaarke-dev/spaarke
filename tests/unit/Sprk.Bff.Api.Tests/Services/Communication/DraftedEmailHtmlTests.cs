using AngleSharp.Html.Parser;
using FluentAssertions;
using Sprk.Bff.Api.Services.Communication;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Communication;

/// <summary>
/// Behavior tests for <see cref="DraftedEmailHtml"/>: a drafted email's formatting is limited to text. Pure transformation,
/// no doubles (ADR-038).
/// </summary>
public class DraftedEmailHtmlTests
{
    private const string PreWrap = "style=\"white-space: pre-wrap;\"";

    /// <summary>Bodies as the email editor writes them.</summary>
    public static TheoryData<string, string> EditorBodies => new()
    {
        { "draft", $"<p class=\"editor-paragraph\"><span {PreWrap}>Hello,</span><br><span {PreWrap}>line two</span></p><p class=\"editor-paragraph\"><span {PreWrap}>Second &amp; last</span></p>" },
        { "marks", $"<p class=\"editor-paragraph\"><b><strong class=\"editor-text-bold\" {PreWrap}>b</strong></b><span {PreWrap}> </span><i><em class=\"editor-text-italic\" {PreWrap}>i</em></i><span {PreWrap}> </span><u><span class=\"editor-text-underline\" {PreWrap}>u</span></u><span {PreWrap}> </span><s><span class=\"editor-text-strikethrough\" {PreWrap}>s</span></s><span {PreWrap}> </span><u><s><i><b><strong class=\"editor-text-bold editor-text-italic editor-text-strikethrough editor-text-underline\" {PreWrap}>all</strong></b></i></s></u></p>" },
        { "headings", $"<h1 class=\"editor-heading-h1\"><span {PreWrap}>a</span></h1><h2 class=\"editor-heading-h2\"><span {PreWrap}>b</span></h2><h3 class=\"editor-heading-h3\"><span {PreWrap}>c</span></h3><blockquote class=\"editor-quote\"><span {PreWrap}>q</span></blockquote>" },
        { "lists", $"<ul class=\"editor-list-ul\"><li value=\"1\" class=\"editor-list-item\"><span {PreWrap}>a</span></li><li value=\"2\" class=\"editor-list-item\"><span {PreWrap}>b</span></li><li value=\"3\" class=\"editor-list-item\"><ul class=\"editor-list-ul\"><li value=\"1\" class=\"editor-list-item\"><span {PreWrap}>n</span></li></ul></li></ul><ol start=\"3\" class=\"editor-list-ol\"><li value=\"3\" class=\"editor-list-item\"><span {PreWrap}>c</span></li></ol>" },
        { "link", $"<p class=\"editor-paragraph\"><a href=\"https://example.test/a?b=1&amp;c=2\" class=\"editor-link\"><span {PreWrap}>matter</span></a><span {PreWrap}> </span><a href=\"mailto:a@example.test\" class=\"editor-link\"><span {PreWrap}>mail</span></a></p>" },
        { "alignment", $"<p class=\"editor-paragraph\" style=\"text-align: center;\"><span {PreWrap}>styled</span></p><p class=\"editor-paragraph\" style=\"text-align: right;\"><span {PreWrap}>r</span></p>" },
        { "subscript", $"<p class=\"editor-paragraph\"><span {PreWrap}>a</span><sub {PreWrap}><span>1</span></sub><sup {PreWrap}><span>2</span></sup><code {PreWrap}><span>c</span></code><mark {PreWrap}><span>m</span></mark></p>" },
        { "pasted picture", $"<p class=\"editor-paragraph\"><span {PreWrap}>xy</span></p><p class=\"editor-paragraph\"><span {PreWrap}>cell</span></p>" },
        { "right to left", $"<p class=\"editor-paragraph\" dir=\"rtl\"><span {PreWrap}>\u05E9\u05DC\u05D5\u05DD</span></p>" },
        { "tabs", $"<p class=\"editor-paragraph\" dir=\"ltr\"><span {PreWrap}>a\tb\tc</span></p>" },
        { "empty", string.Empty },
    };

    [Theory]
    [MemberData(nameof(EditorBodies))]
    public void Reduce_WithABodyOfTheEditor_LeavesItAsItIs(string name, string html)
    {
        var result = DraftedEmailHtml.Reduce(html);

        result.Outcome.Should().Be(DraftedEmailHtmlOutcome.Reduced, name);
        result.Html.Should().Be(html.Replace(";\"", "\""), "the last declaration of a style is written without its semicolon");
        result.HasRemovals.Should().BeFalse(result.ToString());
        result.DifferingLinks.Should().HaveCount(name == "link" ? 2 : 0);
    }

    [Theory]
    [InlineData("<a href=\"mailto:a@example.test\" target=\"_blank\" title=\"t\" rel=\"noopener\">mail</a>", "<a href=\"mailto:a@example.test\">mail</a>")]
    [InlineData("<a href=\"https://example.test/a\" target=\"_self\" rel=\"nofollow\">web</a>", "<a href=\"https://example.test/a\">web</a>")]
    [InlineData("<code spellcheck=\"false\" style=\"white-space: pre-wrap\">c</code>", "<code style=\"white-space: pre-wrap\">c</code>")]
    [InlineData("<p title=\"t\" DIR=RTL STYLE='Text-Align:CENTER'>x", "<p dir=\"rtl\" style=\"text-align: center\">x</p>")]
    [InlineData("<P class=' editor-paragraph\n editor-paragraph '>x</P>", "<p class=\"editor-paragraph\">x</p>")]
    [InlineData("<a href=\" HTTPS://EXAMPLE.test:443/A\n\">x</a>", "<a href=\"https://example.test/A\">x</a>")]
    [InlineData("<ol start=' 007 '><li value=0>x</ol>", "<ol start=\"7\"><li value=\"0\">x</li></ol>")]
    [InlineData("<html><head></head><body><!-- note --><p>x</p></body></html>", "<p>x</p>")]
    public void Reduce_WithTheSameContentWrittenInAnotherWay_CountsNothing(string html, string expected)
    {
        var result = DraftedEmailHtml.Reduce(html);

        result.Html.Should().Be(expected);
        result.HasRemovals.Should().BeFalse(result.ToString());
    }

    /// <summary>What is left out, what stays, and the count of each part.</summary>
    public static TheoryData<string, string, string> LeftOut => new()
    {
        // Elements. An unknown wrapper leaves its text, on a line of its own where it had one.
        { "a<font color=red>b</font>c", "abc", "Element=1" },
        { "<div>one</div><div>two <b>bold</b></div>three", "one<br>two <b>bold</b><br>three", "Element=2" },
        { "<pre>one\ntwo</pre>", "one<br>two", "Element=1" },
        { "a<pre>\none\r\n\n<b>two\nthree</b>\n</pre>b\nc", "a<br>one<br><br><b>two<br>three</b><br>b\nc", "Element=1" },
        { "<pre>one <a href=https://example.test/a>two\nthree</a></pre>", "one <a href=\"https://example.test/a\">two\nthree</a>", "Element=1" },
        { "<section><p>one</p></section><p>two</p>", "<p>one</p><p>two</p>", "Element=1" },
        { "<table><tr><td>Invoice 0</td><td>12,500</td></tr><tr><th>Sum<th>300</table>End", "Invoice 0 12,500<br>Sum 300<br>End", "Element=1" },
        { "x<hr>y", "x<br>y", "Element=1" },
        { "a<script>b</script><style>p { color: red }</style><title>t</title>c", "ac", "Element=3" },
        { "a<object data=x><p>b</p></object><iframe src=x>b</iframe><textarea>b</textarea>c", "ac", "Element=3" },
        { "<html><head><title>t</title></head><body>x</body></html>", "x", "Element=1" },

        // Attributes.
        { "<p onclick=x id=a data-a=b lang=en>x</p>", "<p>x</p>", "Attribute=4" },
        { "<p dir=up href=https://example.test>x</p>", "<p>x</p>", "Attribute=2" },
        { "<ol start=10000><li value=-1>a<li value=1.5>b<li value=x>c</ol><p value=1 start=1>d", "<ol><li>a</li><li>b</li><li>c</li></ol><p>d</p>", "Attribute=6" },
        { "<html lang=en><body bgcolor=red class=editor-paragraph style='text-align:left'>x", "x", "Attribute=2, Class=1, Style=1" },

        // Classes and styles.
        { "<p class='editor-paragraph hidden x'>x</p><p class=Editor-Paragraph>y</p>", "<p class=\"editor-paragraph\">x</p><p>y</p>", "Class=3" },
        { "<p style='color:red;text-align:end;font-size:1px'>x</p>", "<p style=\"text-align: end\">x</p>", "Style=2" },
        { "<p style='white-space:pre-wrap'>x</p><span style='text-align:left'>y</span><b style='white-space:pre-wrap'>z</b>", "<p>x</p><span>y</span><b>z</b>", "Style=3" },
        { "<span style='white-space:nowrap'>x</span><p style='text-align:var(--a)'>y</p>", "<span>x</span><p>y</p>", "Style=2" },
        { "<p style='no declaration; :; text-align:center !important'>x</p>", "<p>x</p>", "Style=3" },
        { "<p style=\"font:'a;b'; width:calc(1px;2px)\">x</p>", "<p>x</p>", "Style=2" },

        // Links.
        { "<p class=\"editor-paragraph\"><a href=\"about:blank\" class=\"editor-link\"><span style=\"white-space: pre-wrap\">j</span></a></p>", "<p class=\"editor-paragraph\"><span style=\"white-space: pre-wrap\">j</span></p>", "Link=1" },
        { "<a href=http://example.test/a>x</a>", "x", "Link=1" },
        { "<a href=\"java\nscript:x\">a</a><a href=data:text/html,x>b</a><a href=//example.test>c</a><a href=/a>d</a><a href=#a>e</a><a href=''>f</a><a href=ftp://example.test>g</a>", "abcdefg", "Link=7" },
        { "<a href=https:example.test>a</a><a href=https:///>b</a><a href=https://example.com@example.test/>c</a>", "abc", "Link=3" },

        // Mail addresses.
        { "<a href='mailto:a@example.test?subject=s&amp;body=b&amp;cc=c@example.test&amp;bcc=d@example.test'>x</a>", "<a href=\"mailto:a@example.test\">x</a>", "MailtoField=4" },
        { "<a href='MAILTO:a%40example.test%2Cb@example.test;c@example.test'>x</a>", "<a href=\"mailto:a@example.test\">x</a>", "MailtoField=2" },
        { "<a href='mailto:?subject=s'>a</a><a href=mailto:example.test>b</a><a href='mailto:a%3Fcc=b@example.test'>c</a>", "abc", "Link=3" },
    };

    [Theory]
    [MemberData(nameof(LeftOut))]
    public void Reduce_WithMoreThanTheListedFormatting_KeepsTheTextAndCountsWhatIsLeftOut(string html, string expected, string counts)
    {
        var result = DraftedEmailHtml.Reduce(html);

        result.Html.Should().Be(expected);
        CountsOf(result).Should().Be(counts);
    }

    [Theory]
    [InlineData("<img src=https://example.test/a.png>", "Element=1")]
    [InlineData("<img srcset='https://example.test/a.png 2x'>", "Element=1")]
    [InlineData("<image href=https://example.test/a.png>", "Element=1")]
    [InlineData("<picture><source srcset=https://example.test/a.png><img src=https://example.test/a.png></picture>", "Element=3")]
    [InlineData("<svg><image href=https://example.test/a.png /><style>@import 'https://example.test/a.css'</style></svg>", "Element=1")]
    [InlineData("<math><mtext><img src=https://example.test/a.png></mtext></math>", "Element=1")]
    [InlineData("<video poster=https://example.test/a.png src=https://example.test/a.mp4></video>", "Element=1")]
    [InlineData("<audio src=https://example.test/a.mp3></audio><embed src=https://example.test/a>", "Element=2")]
    [InlineData("<input type=image src=https://example.test/a.png>", "Element=1")]
    [InlineData("<link rel=stylesheet href=https://example.test/a.css>", "Element=1")]
    [InlineData("<meta http-equiv=refresh content='0;url=https://example.test/'>", "Element=1")]
    [InlineData("<base href=https://example.test/>", "Element=1")]
    [InlineData("<style>@import url(https://example.test/a.css);</style>", "Element=1")]
    [InlineData("<table background=https://example.test/a.png><td background=https://example.test/a.png></table>", "Element=1")]
    [InlineData("<body background=https://example.test/a.png>", "Attribute=1")]
    [InlineData("<body style='background:url(https://example.test/a.png)'>", "Style=1")]
    [InlineData("<p background=https://example.test/a.png src=https://example.test/a.png></p>", "Attribute=2")]
    [InlineData("<p style='background:url(https://example.test/a.png)'></p>", "Style=1")]
    [InlineData("<p style='background-image:URL( \"https://example.test/a;b.png\" )'></p>", "Style=1")]
    [InlineData("<p style='b\\61 ckground:u\\72l(https://example.test/a.png)'></p>", "Style=1")]
    [InlineData("<p style='list-style:/**/url(//example.test/a.png);content:image-set(\"https://example.test/a.png\" 1x)'></p>", "Style=2")]
    [InlineData("<p style='text-align:center url(https://example.test/a.png)'></p>", "Style=1")]
    [InlineData("<span style='white-space:pre-wrap/**/;--a:url(https://example.test/a.png)'></span>", "Style=2")]
    public void Reduce_WithSomethingThatLoadsFromAnAddress_LeavesNoAddress(string html, string counts)
    {
        var result = DraftedEmailHtml.Reduce("before" + html + "after");

        result.Outcome.Should().Be(DraftedEmailHtmlOutcome.Reduced);
        result.Html.Should().StartWith("before").And.EndWith("after").And.NotContain("example").And.NotContainEquivalentOf("url");
        CountsOf(result).Should().Be(counts);
    }

    [Theory]
    [InlineData("https://example.test/a", "https://example.com/a")]
    [InlineData("https://example.test/", "example.com")]
    [InlineData("https://example.test/", "see www.example.com/a.")]
    [InlineData("https://example.test/", "http://example.com")]
    [InlineData("https://example.test/", "ex<b>ample</b>.com")]
    [InlineData("https://example.test/", "example.test.example.com")]
    [InlineData("https://example.test/", "https://example.test@example.com")]
    [InlineData("https://example.test/", "https:example.com")]
    [InlineData("https://example.test/", "example.test or example.com")]
    [InlineData("https://example.test/", "the site (example.com), today")]
    [InlineData("https://example.test/", "10.0.0.1")]
    [InlineData("https://example.test/", "https://localhost/a")]
    [InlineData("https://example.test/", "\uFF45xample.com")]
    [InlineData("https://example.test/", "a@example.test")]
    [InlineData("https://example.com/", "sub.example.com")]
    [InlineData("https://www.example.com/", "sub.example.com")]
    [InlineData("https://www.example.test/", "www.www.example.test")]
    [InlineData("https://www.com/", "https://com/")]
    [InlineData("https://example.test/", "example\u3002com")]
    [InlineData("https://example.test/", "example\uFF61com")]
    [InlineData("https://example.test/", "\uF0B7 example.com")]
    [InlineData("https://example.test/", "EXAMPLE.COM")]
    [InlineData("https://example.test/", "\uFFFE example.com")]
    [InlineData("https://example.test/", "See example.com.")]
    [InlineData("https://example.test/", "contract.final.com")]
    [InlineData("https://example.test/", "example.legal")]
    [InlineData("https://example.test/", "files.zip")]
    [InlineData("https://example.test/", "example.\u0441om")]
    [InlineData("https://example.test/", "\u0435xample.js")]
    [InlineData("https://example.test/", "xn--xample-2of.js")]
    [InlineData("https://example.test/", "example.xn--p1ai")]
    [InlineData("https://example.test/", "www.example.js")]
    [InlineData("https://example.test/", "example.js/a")]
    [InlineData("https://example.test/", "example.js:8443")]
    [InlineData("mailto:a@example.test", "b@example.test")]
    [InlineData("mailto:a@example.test", "a@example.com")]
    [InlineData("mailto:a@example.test", "Mail: a@example.com!")]
    [InlineData("mailto:a@example.test", "example.com")]
    public void Reduce_WithLinkTextThatNamesAnotherAddress_TakesTheLinkAndKeepsTheText(string target, string text)
    {
        var result = DraftedEmailHtml.Reduce($"<p><a href=\"{target}\">{text}</a></p>");

        result.Html.Should().Be($"<p>{text}</p>");
        CountsOf(result).Should().Be("Link=1");
        result.DifferingLinks.Should().BeEmpty();
    }

    [Theory]
    [InlineData("https://example.test/a", "the matter")]
    [InlineData("https://example.test/a", "example.test")]
    [InlineData("https://example.test/a", "See https://example.test/b.")]
    [InlineData("https://example.test/", "www.example.test")]
    [InlineData("https://www.example.test/", "example.test")]
    [InlineData("https://www.example.test/", "See https://example.test/a")]
    [InlineData("https://example.test/a", "123 S.Ct. 456")]
    [InlineData("https://example.test/a", "Fed.R.Evid. 401")]
    [InlineData("https://example.test/a", "J.Smith memo")]
    [InlineData("https://example.test/a", "3.Termination")]
    [InlineData("https://example.test/a", "Node.js guide")]
    [InlineData("https://example.test/a", "(Node.js):")]
    [InlineData("https://example.test/a", "\uFFFE the matter")]
    [InlineData("https://example.test/a", "review.Please see")]
    [InlineData("https://example.test/a", "Budget.xlsm\u2026")]
    [InlineData("https://example.test/a", "\u00DCber-")]
    [InlineData("https://example.test/a", "\u05D4\u05E1\u05DB\u05DD-")]
    [InlineData("https://example.test/a", "Kl\uFFFDger")]
    [InlineData("https://example.test/a", "\uF0B7 the matter")]
    [InlineData("https://example.test/a", "\U0001FAE9")]
    [InlineData("https://example.test/a", "EXAMPLE.TEST's page")]
    [InlineData("https://example.test/a", "Agreement.docx, clause 12.3.4 (e.g. U.S. and/or 1.2)")]
    [InlineData("https://example.test/a", "example.test/files/readme.md")]
    [InlineData("https://example.cc/o.test/x", "https://example.c\u2105.test/x")]
    [InlineData("https://example.testa/c.example/x", "https://example.test\u2100.example/x")]
    [InlineData("https://example.test/a", "https\uFF1A\uFF0F\uFF0Fexample.test/a")]
    [InlineData("mailto:a@example.test", "a\uFF20example.test")]
    [InlineData("https://example.test/a", "")]
    [InlineData("mailto:a@example.test", "Write to a@example.test")]
    [InlineData("mailto:o'brien@example.test", "Mail:o'brien@example.test")]
    public void Reduce_WithLinkTextThatIsNotTheAddress_KeepsAndReportsTheLink(string target, string text)
    {
        var html = $"<p><a href=\"{target}\">{text}</a></p>";

        var result = DraftedEmailHtml.Reduce(html);

        result.Html.Should().Be(html);
        result.HasRemovals.Should().BeFalse();
        result.DifferingLinks.Should().Equal(new DraftedEmailLink(text, target.Replace("mailto:", null)));
    }

    [Theory]
    [InlineData("https://example.test/a?b=1", "https://example.test/a?b=1")]
    [InlineData("https://example.test/", "example.test")]
    [InlineData("https://example.test/a", " Example.Test/a\n")]
    [InlineData("mailto:a@example.test", "A@Example.test")]
    [InlineData("mailto:a@example.test", "mailto:a@example.test")]
    public void Reduce_WithLinkTextThatIsTheAddress_ReportsNoLink(string target, string text)
    {
        var result = DraftedEmailHtml.ReduceWithAddresses($"<a href=\"{target}\">{text}</a>");

        result.Html.Should().Be($"<a href=\"{target}\">{text}</a>");
        result.HasRemovals.Should().BeFalse();
        result.DifferingLinks.Should().BeEmpty();
    }

    // "b\u00FCcher.example" is xn--bcher-kva.example; the second letter of "\u0435xample.com" is a Cyrillic one.
    [Theory]
    [InlineData("https://b\u00FCcher.example/", "b\u00FCcher.example")]
    [InlineData("https://xn--bcher-kva.example/", "B\u00DCCHER.example")]
    [InlineData("https://b\u00FCcher.example/", "xn--bcher-kva.example")]
    [InlineData("https://b\u00FCcher.example/", "bu\u0308cher.example")]
    public void Reduce_WithTheSameHostInTwoSpellings_KeepsTheLink(string target, string text)
    {
        var result = DraftedEmailHtml.Reduce($"<a href=\"{target}\">{text}</a>");

        result.Html.Should().Be($"<a href=\"https://xn--bcher-kva.example/\">{text}</a>");
        result.HasRemovals.Should().BeFalse();
        result.DifferingLinks.Should().BeEmpty();
    }

    [Theory]
    [InlineData("https://example.com/", "\u0435xample.com")]
    [InlineData("https://\u0435xample.com/", "example.com")]
    [InlineData("mailto:a@example.com", "a@\u0435xample.com")]
    public void Reduce_WithAHostThatOnlyLooksTheSame_TakesTheLink(string target, string text)
    {
        var result = DraftedEmailHtml.Reduce($"<a href=\"{target}\">{text}</a>");

        result.Html.Should().Be(text);
        CountsOf(result).Should().Be("Link=1");
    }

    [Fact]
    public void ReduceWithAddresses_WithAHostInOtherLetters_ShowsItsAsciiForm()
    {
        var result = DraftedEmailHtml.ReduceWithAddresses("<a href=\"https://\u0435xample.com/\">our site</a>");

        result.Html.Should().Be("<a href=\"https://xn--xample-2of.com/\">our site</a> (https://xn--xample-2of.com/)");
    }

    [Theory]
    [InlineData("\u200B", "zero width space")]
    [InlineData("\u00AD", "soft hyphen")]
    [InlineData("\u2060", "word joiner")]
    [InlineData("\uFEFF", "byte order mark")]
    [InlineData("\u3164", "filler")]
    [InlineData("\u202E", "right-to-left override")]
    [InlineData("\u2067", "right-to-left isolate")]
    [InlineData("\u200F", "right-to-left mark")]
    [InlineData("\U000E0061", "tag letter")]
    public void Reduce_WithAnInvisibleCharacterInLinkText_ComparesWithoutItAndCountsIt(string character, string name)
    {
        var same = DraftedEmailHtml.Reduce($"<a href=\"https://example.test/\">exam{character}ple<b>.te{character}st</b></a>");
        var other = DraftedEmailHtml.Reduce($"<a href=\"https://example.test/\">exam{character}ple.com</a>");

        same.Html.Should().Be("<a href=\"https://example.test/\">example<b>.test</b></a>", name);
        CountsOf(same).Should().Be("LinkCharacter=2");
        same.DifferingLinks.Should().BeEmpty();
        other.Html.Should().Be("example.com");
        CountsOf(other).Should().Be("Link=1, LinkCharacter=1");
    }

    [Theory]
    [InlineData("\u0001")]
    [InlineData("\u0085")]
    [InlineData("\u034F")]
    [InlineData("\u061C")]
    [InlineData("\u115F")]
    [InlineData("\u1160")]
    [InlineData("\u17B4")]
    [InlineData("\u180E")]
    [InlineData("\uFE0F")]
    [InlineData("\uFFF9")]
    [InlineData("\uFFA0")]
    [InlineData("\U0001BCA0")]
    [InlineData("\U0001D173")]
    public void Reduce_WithACharacterThatShowsNothingInLinkText_ComparesWithoutIt(string character)
    {
        var result = DraftedEmailHtml.Reduce($"<a href=\"https://example.test/\">example.{character}com</a>");

        result.Html.Should().Be("example.com");
        CountsOf(result).Should().Be("Link=1, LinkCharacter=1");
    }

    [Theory]
    [InlineData("\u2006")]
    [InlineData("\u2008")]
    [InlineData("\u2009")]
    [InlineData("\u200A")]
    [InlineData("\u202F")]
    [InlineData("\u205F")]
    [InlineData("\u2028")]
    [InlineData("\u2029")]
    public void Reduce_WithANarrowSpaceInLinkText_ComparesWithAndWithoutIt(string space)
    {
        DraftedEmailHtml.Reduce($"<a href=\"https://example.test/\">example{space}.com</a>").Html.Should().Be($"example{space}.com");
        DraftedEmailHtml.Reduce($"<a href=\"https://example.test/\">example{space}.com{space}today</a>").Html.Should().Be($"example{space}.com{space}today");
        DraftedEmailHtml.Reduce($"<a href=\"https://example.test/\">example.c{space}om{space}today</a>").Html.Should().Be($"example.c{space}om{space}today");
        DraftedEmailHtml.Reduce($"<a href=\"https://example.test/\">see{space}example.com</a>").Html.Should().Be($"see{space}example.com");

        var kept = DraftedEmailHtml.Reduce($"<a href=\"https://example.test/\">the{space}matter</a>");
        kept.Html.Should().Be($"<a href=\"https://example.test/\">the{space}matter</a>");
        kept.HasRemovals.Should().BeFalse();
    }

    [Fact]
    public void Reduce_WithAHostSplitByElementsInLinkText_ReadsItAsOneWord()
    {
        DraftedEmailHtml.Reduce("<a href=\"https://example.test/\">exam<b>ple.</b><i>co</i>m</a>").Html
            .Should().Be("exam<b>ple.</b><i>co</i>m");
    }

    [Fact]
    public void TopLevelDomains_HoldTheWholeList()
    {
        TopLevelDomains.All.Should().HaveCount(1435).And.Contain(
            ["com", "net", "org", "legal", "law", "io", "zip", "aaa", "zw", "xn--p1ai", "xn--fiqs8s", "xn--vermgensberatung-pwb"]);
        TopLevelDomains.All.Should().OnlyContain(domain => domain.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-'));
    }

    [Fact]
    public void Reduce_WithADirectionInALink_LeavesItOutThereAndKeepsItOutside()
    {
        var result = DraftedEmailHtml.Reduce(
            "<p dir=\"rtl\"><a href=\"https://example.test/\" dir=\"rtl\"><span dir=\"ltr\">one</span><b dir=\"rtl\">two</b></a></p>");

        result.Html.Should().Be("<p dir=\"rtl\"><a href=\"https://example.test/\"><span>one</span><b>two</b></a></p>");
        CountsOf(result).Should().Be("Attribute=3");
    }

    [Theory]
    [InlineData("https://exam\u2026ple.test/")]
    [InlineData("https://exam\u200Dple.test/")]
    [InlineData("https://exam\uFFFDple.test/")]
    [InlineData("https://example.test:99999/")]
    public void Reduce_WithATargetThatIsNoAddress_TakesTheLinkAndKeepsTheBody(string target)
    {
        var result = DraftedEmailHtml.Reduce($"<p>Dear all</p><a href=\"{target}\">the matter</a>");

        result.Html.Should().Be("<p>Dear all</p>the matter");
        CountsOf(result).Should().Be("Link=1");
    }

    [Fact]
    public void Reduce_WithAPortAQueryAndAFragment_KeepsThem()
    {
        const string html = "<a href=\"https://example.test:8443/a?b=1#c\">the matter</a>";

        var result = DraftedEmailHtml.Reduce(html);

        result.Html.Should().Be(html);
        result.DifferingLinks.Should().Equal(new DraftedEmailLink("the matter", "https://example.test:8443/a?b=1#c"));
    }

    [Fact]
    public void Reduce_WithMoreLinkTextThanIsCompared_TakesTheLinkAndKeepsTheText()
    {
        var longest = new string('a', 2000);
        var marks = "a" + string.Concat(Enumerable.Repeat("\u0315\u0300", 45_000));

        DraftedEmailHtml.Reduce($"<a href=\"https://example.test/\">{longest}</a>").HasRemovals.Should().BeFalse();
        DraftedEmailHtml.Reduce($"<a href=\"https://example.test/\">{longest}a</a>").Html.Should().Be(longest + "a");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        DraftedEmailHtml.Reduce($"<a href=\"https://a.b\">{marks}</a>").Html.Should().Be(marks);
        clock.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(10), "comparing all of it takes far longer");
    }

    [Fact]
    public void Reduce_WithABodyThatDoesNotSettle_GivesNoBody()
    {
        const string body = "<div>Dear all</div>";

        var result = DraftedEmailHtml.Reduce(body, writeAddresses: false, maxPasses: 1);

        result.Outcome.Should().Be(DraftedEmailHtmlOutcome.Failed);
        result.Html.Should().BeNull();
        result.HasRemovals.Should().BeFalse();
        DraftedEmailHtml.Reduce(body, writeAddresses: false, maxPasses: 2).Html.Should().Be("Dear all");
    }

    [Fact]
    public void Reduce_WithAFaultWhileReading_GivesNoBodyAndNoException()
    {
        // On a small stack the walk stops itself before the stack ends, with an exception.
        var body = string.Concat(Enumerable.Repeat("<span>", 900)) + "Dear all" + string.Concat(Enumerable.Repeat("</span>", 900));
        DraftedEmailHtml.Reduce(body).Outcome.Should().Be(DraftedEmailHtmlOutcome.Reduced);

        DraftedEmailHtmlResult? result = null;
        var thread = new Thread(() => result = DraftedEmailHtml.Reduce(body), 256 * 1024);
        thread.Start();
        thread.Join();

        result!.Outcome.Should().Be(DraftedEmailHtmlOutcome.Failed);
        result.Html.Should().BeNull();
        result.DifferingLinks.Should().BeEmpty();
    }

    [Fact]
    public void Reduce_WithAnInvisibleCharacterOutsideALink_LeavesIt()
    {
        const string html = "<p>\u05D0\u200F! \U0001F468\u200D\U0001F469</p>";

        var result = DraftedEmailHtml.Reduce(html);

        result.Html.Should().Be(html);
        result.HasRemovals.Should().BeFalse();
    }

    [Theory]
    [InlineData("See <a href=https://example.test/a?b=1&amp;c=2>the <b>matter</b></a>.", "See <a href=\"https://example.test/a?b=1&amp;c=2\">the <b>matter</b></a> (https://example.test/a?b=1&amp;c=2).")]
    [InlineData("<a href='mailto:a@example.test?subject=s'>Write</a>", "<a href=\"mailto:a@example.test\">Write</a> (a@example.test)")]
    [InlineData("<ul><li><a href=https://example.test/><img src=x></a></li></ul>", "<ul><li><a href=\"https://example.test/\"></a> (https://example.test/)</li></ul>")]
    [InlineData("<a href=https://example.test/a>one</a><a href=https://example.test/b>two</a>", "<a href=\"https://example.test/a\">one</a> (https://example.test/a)<a href=\"https://example.test/b\">two</a> (https://example.test/b)")]
    public void ReduceWithAddresses_WithALinkTextThatIsNotTheAddress_WritesTheAddressBehindItAsText(string html, string expected)
    {
        var result = DraftedEmailHtml.ReduceWithAddresses(html);

        result.Html.Should().Be(expected);
        DraftedEmailHtml.ReduceWithAddresses(expected).Html.Should().Be(expected, "an address that stands there already is not written again");
        DraftedEmailHtml.Reduce(expected).Html.Should().Be(expected);
    }

    // "{0}" is the link, as the editor writes one: its words in a span, and the text around it in spans too.
    [Theory]
    [InlineData("<p class=\"editor-paragraph\"><span style=\"white-space: pre-wrap\">See </span>{0}<span style=\"white-space: pre-wrap\"> (https://example.test/a) now</span></p>")]
    [InlineData("<p class=\"editor-paragraph\">{0}<span style=\"white-space: pre-wrap\"> (</span><span style=\"white-space: pre-wrap\">https://example.test/a</span><span style=\"white-space: pre-wrap\">).</span></p>")]
    [InlineData("<p>{0}<span> </span><strong class=\"editor-text-bold\"><span>(https://</span>example.test/a</strong>)</p>")]
    [InlineData("<p><b><i>{0}</i></b> (https://example.test/a)</p>")]
    [InlineData("<b>{0}</b><span></span> (https://example.test/a)")]
    public void ReduceWithAddresses_WithTheAddressBehindTheLinkInInlineElements_WritesItNoSecondTime(string body)
    {
        var html = string.Format(body, "<a href=\"https://example.test/a\" class=\"editor-link\"><span style=\"white-space: pre-wrap\">the matter</span></a>");

        var result = DraftedEmailHtml.ReduceWithAddresses(html);

        result.Html.Should().Be(html);
        result.DifferingLinks.Should().Equal(new DraftedEmailLink("the matter", "https://example.test/a"));
    }

    [Theory]
    [InlineData("<p>{0}</p><p> (https://example.test/a)</p>")]
    [InlineData("<p><b>{0}</b><br> (https://example.test/a)</p>")]
    [InlineData("<ul><li>{0}</li></ul> (https://example.test/a)")]
    [InlineData("<p>{0}<span> (</span><a>https://example.test/a</a>)</p>")]
    [InlineData("<p>{0}<span> (https://example.test/</span><b>b)</b></p>")]
    [InlineData("<p>{0}<span> and then (https://example.test/a)</span></p>")]
    public void ReduceWithAddresses_WithTheAddressOnAnotherLineOrNotRightBehindTheLink_WritesItBehindTheLink(string body)
    {
        const string link = "<a href=\"https://example.test/a\">the matter</a>";

        var result = DraftedEmailHtml.ReduceWithAddresses(string.Format(body, link));

        result.Html.Should().Be(string.Format(body, link + " (https://example.test/a)"));
    }

    [Fact]
    public void Reduce_WithALinkInsideALink_ComparesEachLinkAsAMailClientReadsIt()
    {
        var result = DraftedEmailHtml.Reduce(
            "<a href=https://example.test/a>one <table><td><a href=https://example.test/b>two</a></table> three</a>");

        result.Html.Should().Be("<a href=\"https://example.test/a\">one </a><a href=\"https://example.test/b\"><br>two</a><br> three");
        result.DifferingLinks.Should().Equal(
            new DraftedEmailLink("one", "https://example.test/a"), new DraftedEmailLink("two", "https://example.test/b"));
    }

    /// <summary>Made-up bodies from a fixed seed: pieces of markup in any order, opened and closed or not.</summary>
    public static IEnumerable<object[]> MixedBodies()
    {
        string[] pieces =
        [
            "<p>", "</p>", "<div>", "</div>", "<a href=https://example.test/a>", "<a href=mailto:a@example.test?cc=b@example.test>",
            "<a href=http://example.test>", "<a>", "</a>", "<table>", "<tr>", "<td>", "</td>", "</table>", "<ul>", "<li value=2>", "</ul>", "<ol start=3>",
            "<b>", "</b>", "<i class='editor-text-italic x'>", "</i>", "<span style='white-space:pre-wrap;color:red'>", "</span>", "<h1>", "<h2 dir=rtl>",
            "</h1>", "<blockquote>", "</blockquote>", "<button>", "</button>", "<pre>", "\n", "</pre>", "<img src=x>", "<br>", "<svg>", "</svg>", "<object>",
            "</object>", "<font size=1>", "</font>", "<form>", "<select>", "<option>", "<math><mi>", "<center>", "<nobr>", "<h3 style='text-align:left'>",
            "text", " ", "&nbsp;", "&amp;lt;", "&#13;", "example.com", "\u200B", "<!--", "-->", "\"", "<", "<marquee>", "<dd>", "<code>", "</code>",
            "<span> (https://example.test/a)</span>", "<span> (</span>", "<b>https://example.test/a</b>", "<span>)</span>", " (a@example.test)",
        ];
        var random = new Random(20270101);
        for (var i = 0; i < 40; i++)
        {
            yield return [string.Concat(Enumerable.Range(0, 1_000).Select(n => pieces[random.Next(pieces.Length)] + (n % 20 == 19 ? "\u0001" : null)))];
        }
    }

    [Theory]
    [MemberData(nameof(MixedBodies))]
    public void Reduce_OnItsOwnResult_ChangesAndCountsNothing(string bodies)
    {
        foreach (var html in bodies.Split('\u0001'))
        {
            var first = DraftedEmailHtml.Reduce(html);
            var second = DraftedEmailHtml.Reduce(first.Html!);
            var withAddresses = DraftedEmailHtml.ReduceWithAddresses(html);

            first.Outcome.Should().Be(DraftedEmailHtmlOutcome.Reduced, html);
            second.Html.Should().Be(first.Html, html);
            second.HasRemovals.Should().BeFalse(html);
            second.DifferingLinks.Should().Equal(first.DifferingLinks);
            DraftedEmailHtml.ReduceWithAddresses(withAddresses.Html!).Html.Should().Be(withAddresses.Html, html);
            NamesOfElementsIn(first.Html!).Should().BeSubsetOf(
            [
                "p", "br", "span", "b", "strong", "i", "em", "u", "s", "h1", "h2", "h3", "blockquote", "ul", "ol", "li", "a", "sub", "sup",
                "code", "mark",
            ]);
        }
    }

    [Theory]
    [InlineData("<div>")]
    [InlineData("<b>")]
    [InlineData("<a href=https://example.test/><table><td>")]
    [InlineData("<ul><li>")]
    public void Reduce_WithVeryDeepNesting_GivesNoBody(string tag)
    {
        var longBody = DraftedEmailHtml.Reduce(string.Concat(Enumerable.Repeat(tag, 200_000)) + "x");
        var shortBody = DraftedEmailHtml.Reduce(string.Concat(Enumerable.Repeat(tag, DraftedEmailHtml.MaxHtmlLength / tag.Length)));

        longBody.Outcome.Should().Be(DraftedEmailHtmlOutcome.TooLarge);
        longBody.Html.Should().BeNull();
        shortBody.Outcome.Should().Be(DraftedEmailHtmlOutcome.TooLarge);
        shortBody.Html.Should().BeNull();
    }

    [Fact]
    public void Reduce_WithABodyUpToTheLimit_TakesItAndNoLongerOne()
    {
        var body = "<p>" + new string('x', DraftedEmailHtml.MaxHtmlLength - 7) + "</p>";

        DraftedEmailHtml.Reduce(body).Html.Should().Be(body);
        DraftedEmailHtml.Reduce(body + " ").Outcome.Should().Be(DraftedEmailHtmlOutcome.TooLarge);
        DraftedEmailHtml.Reduce(new string('x', 20_000_000)).Outcome.Should().Be(DraftedEmailHtmlOutcome.TooLarge);
    }

    [Fact]
    public void Reduce_WithABodyThatBecomesLongerThanTheLimit_GivesNoBody()
    {
        var link = $"<a href=https://example.test/{new string('a', 900)}>x</a>";
        var body = string.Concat(Enumerable.Repeat(link, 100));

        DraftedEmailHtml.Reduce(body).Outcome.Should().Be(DraftedEmailHtmlOutcome.Reduced);
        DraftedEmailHtml.ReduceWithAddresses(body).Outcome.Should().Be(DraftedEmailHtmlOutcome.TooLarge);
        DraftedEmailHtml.Reduce(new string('&', 50_000)).Outcome.Should().Be(DraftedEmailHtmlOutcome.TooLarge);
    }

    [Theory]
    [InlineData("", false)]
    [InlineData(" \n", false)]
    [InlineData("<p><br></p>", false)]
    [InlineData("<img src=x><script>x</script>", false)]
    [InlineData("<p>&nbsp;\u200B</p>", false)]
    [InlineData("<p>x</p>", true)]
    public void HasText_SaysWhetherTheBodyShowsText(string html, bool expected)
    {
        var result = DraftedEmailHtml.Reduce(html);

        result.Outcome.Should().Be(DraftedEmailHtmlOutcome.Reduced);
        result.HasText.Should().Be(expected);
    }

    [Fact]
    public void ToString_OfAResultAndALink_ShowsTheOutcomeAndCountsOnly()
    {
        var result = DraftedEmailHtml.Reduce("<div>secret</div><img src=x><a href=https://example.test/private>words</a>");

        result.ToString().Should().Be("Reduced; removed: Element=2; differing links: 1");
        result.DifferingLinks.Single().ToString().Should().Be("DraftedEmailLink");
        $"{result with { Outcome = DraftedEmailHtmlOutcome.Failed }}".Should().NotContain("secret");
        DraftedEmailHtml.Reduce("x").ToString().Should().Be("Reduced; removed: none; differing links: 0");
    }

    private static string CountsOf(DraftedEmailHtmlResult result) =>
        string.Join(", ", result.Removed.OrderBy(part => part.Key).Select(part => $"{part.Key}={part.Value}"));

    private static IEnumerable<string> NamesOfElementsIn(string html) =>
        new HtmlParser().ParseDocument(html).Body!.QuerySelectorAll("*").Select(element => element.LocalName);
}
