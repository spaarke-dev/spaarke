// DATA-MUTATION: the body spaarke_send_email sends. A drafted email's formatting is limited to text, at Send: what goes out is the output of
// DraftedEmailHtml.Reduce, and a body something was left out of, one that is too long or unreadable, and one with links the person has not been
// shown send nothing and keep nothing under the retry key. Same host and seams as SendEmailToolTests.cs (one class, so one host). The body that is
// checked is the one the email channel was asked to send. KEEP path: data-mutation.

using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using ModelContextProtocol.Protocol;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Documents;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Email;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Services.Communication.Models;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Mcp.Email;

public sealed partial class SendEmailToolTests
{
    // ---- 11. something was left out: nothing is sent, and the reduced body can be sent ------------------------------------------------

    /// <summary>What the body has, the body, and a part of it that must not be in the email that goes out.</summary>
    public static TheoryData<string, string, string> BodiesWithMoreThanText => new()
    {
        { "a script", "<p>Dear all</p><script>run()</script>", "run()" },
        { "a frame", "<p>Dear all</p><iframe src=\"https://example.test/f\"></iframe>", "iframe" },
        { "a form", "<form action=\"https://example.test/f\"><p>Dear all</p><input name=\"n\"></form>", "example.test" },
        { "an event handler", "<p onclick=\"run()\">Dear all</p>", "onclick" },
        { "a remote image", "<p>Dear all<img src=\"https://example.test/a.png\"></p>", "example.test" },
        { "a remote style sheet", "<style>@import url(https://example.test/a.css);</style><p>Dear all</p>", "example.test" },
        { "a remote background", "<p style=\"background:url(https://example.test/a.png)\">Dear all</p>", "example.test" },
        { "an http link", "<p>Dear all, <a href=\"http://example.test/a\">the matter</a></p>", "href" },
        { "a javascript link", "<p>Dear all, <a href=\"javascript:run()\">the matter</a></p>", "run()" },
        { "a data link", "<p>Dear all, <a href=\"data:text/html,x\">the matter</a></p>", "data:" },
        { "a relative link", "<p>Dear all, <a href=\"/a\">the matter</a></p>", "href" },
        { "a mail link with more than an address", "<p>Dear all, <a href=\"mailto:a@example.test?bcc=b@example.test\">a@example.test</a></p>", "bcc" },
        { "a link whose words name another address", "<p>Dear all, <a href=\"https://example.test/\">example.com</a></p>", "https://example.test" },
        { "an invisible character in a link", "<p>Dear all, <a href=\"https://example.test/\">example\u200B.test</a></p>", "\u200B" },
        { "text that is not displayed", "<p>Dear all<span style=\"display:none\"> and others</span></p>", "display" },
        { "text in the colour of the page", "<p>Dear all<span style=\"color:#ffffff\"> and others</span></p>", "color" },
        { "text of no size", "<p>Dear all<span style=\"font-size:0\"> and others</span></p>", "font-size" },
        { "a class of its own", "<p class=\"own-class\">Dear all</p>", "own-class" },
        { "a table", "<table><tr><td>Dear all</td></tr></table>", "table" },
    };

    [Theory]
    [MemberData(nameof(BodiesWithMoreThanText))]
    public async Task SendEmail_WithABodySomethingIsLeftOutOf_SendsNothing_AndTheReducedBodyIsSentNext(string what, string body, string leftOut)
    {
        var arguments = Arguments();
        arguments["body"] = body;
        _world.Host.Probe.Calls.Clear();

        var refused = await _world.SendAsync(_world.CallerContext(), arguments);

        var (code, status, message) = ErrorOf(refused);
        (code, status).Should().Be((SendEmailTool.BodyReducedReasonCode, StatusCodes.Status400BadRequest), what);
        code.Should().Be("mcp.email_body_reduced");
        TextOf(refused).Should().Be(message).And.Be(SendEmailTool.BodyReduced.Message, "the text content is fixed");
        await NothingHappenedAsync(arguments);
        var reducedBody = ReviewOf(refused).GetProperty("reducedBody").GetString()!;
        reducedBody.Should().Contain("Dear all").And.NotContain(leftOut);

        // The same key: nothing was kept under it. The second call goes through the same authorization and key check as any send.
        arguments["body"] = reducedBody;
        var sent = await _world.SendAsync(_world.CallerContext(), arguments);

        TextOf(sent).Should().Be(SentUnfiled, "the reduced body has nothing more to leave out");
        SentBody().Should().Be(reducedBody);
        StoredRow().GetAttributeValue<string>("sprk_body").Should().Be(reducedBody, "the record holds the body that went out");
        _world.Host.Probe.Calls.Should().NotBeEmpty("the reduced body is authorized like any other");
        (await StoredAsync(KeyOf(arguments)))!.CommunicationId.Should().NotBeNull();
        TextOf(await _world.SendAsync(_world.CallerContext(), arguments)).Should().Be(ReplayedUnfiled);
        _world.SendCalls.Should().Be(1);
    }

    [Fact]
    public async Task SendEmail_WithAReducedBody_ForAMatterTheCallerMayNotFileTo_IsTheAuthorizations403()
    {
        _world.CallerMay(Matter, AccessRights.Read);
        var arguments = Arguments();
        arguments["body"] = "<p onclick=\"run()\">Dear all</p>";

        var refused = await _world.SendAsync(_world.CallerContext(), arguments);
        arguments["body"] = ReviewOf(refused).GetProperty("reducedBody").GetString();
        var denied = await _world.SendAsync(_world.CallerContext(), arguments);

        (ErrorOf(denied).ReasonCode, ErrorOf(denied).Status).Should().Be(
            (CommunicationRecordAuthorizationFilter.SendDenyReasonCode, StatusCodes.Status403Forbidden));
        _world.SendCalls.Should().Be(0);
    }

    [Fact]
    public async Task SendEmail_WithABodySomethingIsLeftOutOf_ListsTheLinksThatRemain_SoOneLookIsEnough()
    {
        var arguments = Arguments();
        arguments["body"] = "<div>Dear all, <a href=\"https://example.test/a\">the matter</a></div>";

        var refused = await _world.SendAsync(_world.CallerContext(), arguments);

        ErrorOf(refused).ReasonCode.Should().Be(SendEmailTool.BodyReducedReasonCode);
        LinksOf(refused).Should().Equal(("the matter", "https://example.test/a"));
        arguments["body"] = ReviewOf(refused).GetProperty("reducedBody").GetString();
        arguments["acknowledgedLinks"] = ReviewOf(refused).GetProperty("links");
        TextOf(await _world.SendAsync(_world.CallerContext(), arguments)).Should().Be(SentUnfiled);
    }

    // ---- 12. what the editor writes is sent ---------------------------------------------------------------------------------------------

    /// <summary>The output of the composer's editor (Lexical 0.41.0, the nodes and class names of RichTextEditor).</summary>
    public static TheoryData<string, string> EditorBodies => new()
    {
        { "two paragraphs", "<p class=\"editor-paragraph\"><span style=\"white-space: pre-wrap;\">Hello,</span><br><span style=\"white-space: pre-wrap;\">line two</span></p><p class=\"editor-paragraph\"><span style=\"white-space: pre-wrap;\">Second &amp; last</span></p>" },
        { "marks", "<p class=\"editor-paragraph\"><b><strong class=\"editor-text-bold\" style=\"white-space: pre-wrap;\">b</strong></b><span style=\"white-space: pre-wrap;\"> </span><i><em class=\"editor-text-italic\" style=\"white-space: pre-wrap;\">i</em></i><span style=\"white-space: pre-wrap;\"> </span><u><span class=\"editor-text-underline\" style=\"white-space: pre-wrap;\">u</span></u><span style=\"white-space: pre-wrap;\"> </span><s><span class=\"editor-text-strikethrough\" style=\"white-space: pre-wrap;\">s</span></s><span style=\"white-space: pre-wrap;\"> </span><u><s><i><b><strong class=\"editor-text-bold editor-text-italic editor-text-strikethrough editor-text-underline\" style=\"white-space: pre-wrap;\">all</strong></b></i></s></u></p>" },
        { "headings", "<h1 class=\"editor-heading-h1\"><span style=\"white-space: pre-wrap;\">a</span></h1><h2 class=\"editor-heading-h2\"><span style=\"white-space: pre-wrap;\">b</span></h2><h3 class=\"editor-heading-h3\"><span style=\"white-space: pre-wrap;\">c</span></h3><blockquote class=\"editor-quote\"><span style=\"white-space: pre-wrap;\">q</span></blockquote>" },
        { "lists", "<ul class=\"editor-list-ul\"><li value=\"1\" class=\"editor-list-item\"><span style=\"white-space: pre-wrap;\">a</span></li><li value=\"2\" class=\"editor-list-item\"><span style=\"white-space: pre-wrap;\">b</span></li><li value=\"3\" class=\"editor-list-item\"><ul class=\"editor-list-ul\"><li value=\"1\" class=\"editor-list-item\"><span style=\"white-space: pre-wrap;\">n</span></li></ul></li></ul><ol start=\"3\" class=\"editor-list-ol\"><li value=\"3\" class=\"editor-list-item\"><span style=\"white-space: pre-wrap;\">c</span></li></ol>" },
        { "aligned paragraphs", "<p class=\"editor-paragraph\" style=\"text-align: center;\"><span style=\"white-space: pre-wrap;\">styled</span></p><p class=\"editor-paragraph\" style=\"text-align: right;\"><span style=\"white-space: pre-wrap;\">r</span></p>" },
        { "pasted marks", "<p class=\"editor-paragraph\"><span style=\"white-space: pre-wrap;\">a</span><sub style=\"white-space: pre-wrap;\"><span>1</span></sub><sup style=\"white-space: pre-wrap;\"><span>2</span></sup><code style=\"white-space: pre-wrap;\"><span>c</span></code><mark style=\"white-space: pre-wrap;\"><span>m</span></mark></p>" },
        { "right to left", "<p class=\"editor-paragraph\" dir=\"rtl\"><span style=\"white-space: pre-wrap;\">\u05E9\u05DC\u05D5\u05DD</span></p>" },
        { "a typed address", "<p class=\"editor-paragraph\" dir=\"ltr\"><a href=\"https://example.test/a\" class=\"editor-link\"><span style=\"white-space: pre-wrap;\">https://example.test/a</span></a></p>" },
    };

    [Theory]
    [MemberData(nameof(EditorBodies))]
    public async Task SendEmail_WithABodyOfTheEditor_SendsIt_WithoutARefusal(string what, string body)
    {
        var arguments = Arguments();
        arguments["body"] = body;

        var result = await _world.SendAsync(_world.CallerContext(), arguments);

        TextOf(result).Should().Be(SentUnfiled, what);
        SentBody().Should().Be(body.Replace(";\"", "\"", StringComparison.Ordinal), "only the semicolon that ends a style is not written");
    }

    [Fact]
    public async Task SendEmail_WhatIsHashedAndSent_IsTheReducedSpelling_SoTheSameEmailInAnotherSpellingIsAReplay()
    {
        var arguments = Arguments();
        arguments["body"] = "<html><body><!-- note --><P>Dear all</P></body></html>";

        var first = await _world.SendAsync(_world.CallerContext(), arguments);
        arguments["body"] = "<p>Dear all</p>";
        var second = await _world.SendAsync(_world.CallerContext(), arguments);

        TextOf(first).Should().Be(SentUnfiled);
        SentBody().Should().Be("<p>Dear all</p>", "the output is sent, not the body that came in");
        TextOf(second).Should().Be(ReplayedUnfiled);
        _world.SendCalls.Should().Be(1);
    }

    [Theory]
    [InlineData("<p class=\"editor-paragraph\"><br></p>")]
    [InlineData("<p>\u200B</p>")]
    [InlineData("<p><a href=\"https://example.test/a\"></a></p>")]
    public async Task SendEmail_WithABodyThatShowsNoText_IsTheServicesEmptyBodyError_AndNothingIsSent(string body)
    {
        var arguments = Arguments();
        arguments["body"] = body;

        var result = await _world.SendAsync(_world.CallerContext(), arguments);

        ErrorOf(result).Should().Be(("VALIDATION_ERROR", StatusCodes.Status400BadRequest, "Body is required."));
        _world.Host.EmailSender.Sent.Should().BeEmpty();
        (await StoredAsync(KeyOf(arguments))).Should().BeNull();
    }

    // ---- 13. links whose words are not their address --------------------------------------------------------------------------------------

    private const string BodyWithTwoLinks =
        "<p>See <a href=\"https://example.test/a?b=1&amp;c=2\">the matter</a> or <a href=\"mailto:a@example.test\">write</a></p>";

    private static readonly object[] BothLinks =
    [
        new { text = "the matter", target = "https://example.test/a?b=1&c=2" }, new { text = "write", target = "a@example.test" },
    ];

    [Fact]
    public async Task SendEmail_WithLinksThePersonHasNotBeenShown_SendsNothingAndListsThem_AndSendsOnceTheyAreAcknowledged()
    {
        var arguments = Arguments();
        arguments["body"] = BodyWithTwoLinks;
        _world.Host.Probe.Calls.Clear();

        var refused = await _world.SendAsync(_world.CallerContext(), arguments);

        var (code, status, message) = ErrorOf(refused);
        (code, status).Should().Be(("mcp.email_links_not_acknowledged", StatusCodes.Status400BadRequest));
        TextOf(refused).Should().Be(message).And.Be(SendEmailTool.LinksNotAcknowledged.Message);
        LinksOf(refused).Should().Equal(("the matter", "https://example.test/a?b=1&c=2"), ("write", "a@example.test"));
        ReviewOf(refused).TryGetProperty("reducedBody", out _).Should().BeFalse("nothing was left out of the body");
        await NothingHappenedAsync(arguments);

        arguments["acknowledgedLinks"] = ReviewOf(refused).GetProperty("links");
        TextOf(await _world.SendAsync(_world.CallerContext(), arguments)).Should().Be(SentUnfiled);
        SentBody().Should().Be(BodyWithTwoLinks);
        TextOf(await _world.SendAsync(_world.CallerContext(), arguments)).Should().Be(ReplayedUnfiled);
        _world.SendCalls.Should().Be(1);
    }

    public static TheoryData<string> OtherAcknowledgements => new() { "one of the two", "another target", "another text", "none", "null" };

    [Theory]
    [MemberData(nameof(OtherAcknowledgements))]
    public async Task SendEmail_WithAnAcknowledgementThatMissesALink_SendsNothingAndListsThemAll(string acknowledgement)
    {
        var arguments = Arguments();
        arguments["body"] = BodyWithTwoLinks;
        arguments["acknowledgedLinks"] = acknowledgement switch
        {
            "one of the two" => BothLinks[..1],
            "another target" => new[] { new { text = "the matter", target = "https://example.test/other" }, BothLinks[1] },
            "another text" => new[] { new { text = "the file", target = "https://example.test/a?b=1&c=2" }, BothLinks[1] },
            "none" => Array.Empty<object>(),
            _ => null,
        };

        var refused = await _world.SendAsync(_world.CallerContext(), arguments);

        ErrorOf(refused).ReasonCode.Should().Be(SendEmailTool.LinksNotAcknowledgedReasonCode);
        LinksOf(refused).Should().HaveCount(2);
        await NothingHappenedAsync(arguments);
    }

    [Fact]
    public async Task SendEmail_WhenThePersonTookOneOfTheShownLinksOut_SendsTheRest()
    {
        var arguments = Arguments();
        arguments["body"] = "<p>See <a href=\"mailto:a@example.test\">write</a></p>";
        arguments["acknowledgedLinks"] = BothLinks;

        TextOf(await _world.SendAsync(_world.CallerContext(), arguments)).Should().Be(SentUnfiled);
    }

    [Theory]
    [InlineData("\"https://example.test/a\"")]
    [InlineData("[\"https://example.test/a\"]")]
    [InlineData("[{\"text\":\"the matter\"}]")]
    [InlineData("[{\"text\":\"the matter\",\"target\":1}]")]
    [InlineData("[{\"text\":\"the matter\",\"target\":\"https://example.test/a\",\"more\":true}]")]
    public async Task SendEmail_WithAnAcknowledgementInAnotherShape_IsAnInvalidArgument_AndNothingIsSent(string acknowledgedLinks)
    {
        var arguments = Arguments();
        arguments["acknowledgedLinks"] = JsonSerializer.Deserialize<JsonElement>(acknowledgedLinks);

        var result = await _world.SendAsync(_world.CallerContext(), arguments);

        ErrorOf(result).Status.Should().Be(StatusCodes.Status400BadRequest);
        ErrorOf(result).Message.Should().Contain("acknowledgedLinks");
        await NothingHappenedAsync(arguments);
    }

    // ---- 14. too long or unreadable -----------------------------------------------------------------------------------------------------------

    public static TheoryData<string, string> BodiesThatCannotBeSent => new()
    {
        { "HTML over the limit", "mcp.email_body_too_large" },
        { "HTML that is over the limit once written", "mcp.email_body_too_large" },
        { "HTML nested too deep", "mcp.email_body_too_large" },
        { "HTML that cannot be read", "mcp.email_body_unreadable" },
        { "plain text over the limit", "mcp.email_body_too_long" },
    };

    [Theory]
    [MemberData(nameof(BodiesThatCannotBeSent))]
    public async Task SendEmail_WithABodyThatIsTooLongOrCannotBeRead_IsRefusedWithItsOwnCode_AndNothingIsSent(string what, string reasonCode)
    {
        var arguments = Arguments();
        arguments["bodyFormat"] = what.StartsWith("plain", StringComparison.Ordinal) ? "PlainText" : "HTML";
        arguments["body"] = what switch
        {
            "HTML over the limit" => "<p>" + new string('x', 100_000 - 6) + "</p>",
            "HTML that is over the limit once written" => new string('&', 50_000),
            "HTML nested too deep" => string.Concat(Enumerable.Repeat("<b>", 30_000)) + "x",
            "HTML that cannot be read" => string.Concat(Enumerable.Repeat("<span>", 900)) + "x" + string.Concat(Enumerable.Repeat("</span>", 900)),
            _ => new string('x', 100_001),
        };
        _world.Host.Probe.Calls.Clear();

        var result = what == "HTML that cannot be read" ? await OnASmallStackAsync(arguments) : await _world.SendAsync(_world.CallerContext(), arguments);

        var (code, status, message) = ErrorOf(result);
        (code, status).Should().Be((reasonCode, StatusCodes.Status400BadRequest));
        TextOf(result).Should().Be(message);
        result.StructuredContent!.Value.TryGetProperty("review", out _).Should().BeFalse("there is no body to show");
        await NothingHappenedAsync(arguments);
    }

    [Theory]
    [InlineData("HTML")]
    [InlineData("PlainText")]
    public async Task SendEmail_WithABodyOfExactlyTheColumnsLength_IsSent(string format)
    {
        var body = format == "HTML" ? "<p>" + new string('x', 100_000 - 7) + "</p>" : new string('x', 100_000);
        var arguments = Arguments();
        arguments["bodyFormat"] = format;
        arguments["body"] = body;

        TextOf(await _world.SendAsync(_world.CallerContext(), arguments)).Should().Be(SentUnfiled);
        SentBody(Enum.Parse<BodyFormat>(format)).Should().Be(body);
    }

    [Fact]
    public async Task SendEmail_WithAPlainTextBody_SendsItAsItIs()
    {
        const string body = "a < b && <script>x</script>\r\n  see http://example.test\t";
        var arguments = Arguments();
        arguments["bodyFormat"] = "PlainText";
        arguments["body"] = body;

        TextOf(await _world.SendAsync(_world.CallerContext(), arguments)).Should().Be(SentUnfiled);
        SentBody(BodyFormat.PlainText).Should().Be(body);
    }

    // ---- 15. a refusal the person must look at fits in one result (NFR-02) -------------------------------------------------------------------

    public static TheoryData<string> BodiesWhoseReviewDoesNotFit => new() { "a long body", "a long body in another script", "many links", "many links and a removal" };

    [Theory]
    [MemberData(nameof(BodiesWhoseReviewDoesNotFit))]
    public async Task SendEmail_WhenWhatThePersonMustCheckDoesNotFitInOneResult_IsTooLarge_WithoutAReview_AndNothingIsSent(string what)
    {
        var links = "<p>" + string.Concat(Enumerable.Range(0, 1_200).Select(i => $"<a href=\"https://example.test/{i}\">the matter</a> ")) + "</p>";
        var arguments = Arguments();
        arguments["body"] = what switch
        {
            "a long body" => "<div>" + new string('x', 70_000) + "</div>",
            "a long body in another script" => "<div>" + new string('\u8A9E', 12_000) + "</div>",
            "many links" => links,
            _ => "<div>" + links + "</div>",
        };
        _world.Host.Probe.Calls.Clear();

        var result = await _world.SendAsync(_world.CallerContext(), arguments);

        ErrorOf(result).Should().Be((SendEmailTool.BodyTooLargeReasonCode, StatusCodes.Status400BadRequest, SendEmailTool.BodyTooLarge.Message));
        TextOf(result).Should().Be(SendEmailTool.BodyTooLarge.Message);
        result.StructuredContent!.Value.TryGetProperty("review", out _).Should().BeFalse("part of a body or of its links is never shown as all of it");
        ComposeEmailTool.WireBytes(result).Should().BeLessThan(DocumentToolSupport.ResultLimitBytes);
        await NothingHappenedAsync(arguments);
    }

    [Theory]
    [InlineData("<div>", "</div>", "mcp.email_body_reduced")]
    [InlineData("<p><a href=\"https://example.test/", "\">the matter</a></p>", "mcp.email_links_not_acknowledged")]
    public async Task SendEmail_AtThe64KiBBoundary_CarriesTheReviewJustUnderAndRefusesAtTheLimit(string before, string after, string reasonCode)
    {
        Task<CallToolResult> SendLetters(int count)
        {
            var arguments = Arguments();
            arguments["body"] = before + new string('x', count) + after;
            return _world.SendAsync(_world.CallerContext(), arguments);
        }

        // The smallest number of letters (one wire byte each) whose review does not fit.
        int low = 1, high = 70_000;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (ErrorOf(await SendLetters(middle)).ReasonCode == reasonCode) { low = middle + 1; } else { high = middle; }
        }

        var carried = await SendLetters(low - 1);
        ErrorOf(await SendLetters(low)).ReasonCode.Should().Be(SendEmailTool.BodyTooLargeReasonCode);
        ErrorOf(carried).ReasonCode.Should().Be(reasonCode);
        ReviewOf(carried).GetRawText().Should().Contain(new string('x', low - 1), "the review is whole");
        ComposeEmailTool.WireBytes(carried).Should().Be(DocumentToolSupport.ResultLimitBytes - 1, "one letter more would reach the limit");
        _world.SendCalls.Should().Be(0);
    }

    // ---- 16. logs carry none of a refused body ----------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("<div>ZQ-BODY-7731</div><img src=\"https://zq-pixel-7731.test/a\"><a href=\"https://zq-target-7731.test/a\">zq-words-7731</a>", "HTML", "mcp.email_body_reduced")]
    [InlineData("<p>ZQ-BODY-7731 <a href=\"https://zq-target-7731.test/a\">zq-words-7731</a></p>", "HTML", "mcp.email_links_not_acknowledged")]
    [InlineData("ZQ-BODY-7731", "HTML long", "mcp.email_body_too_large")]
    [InlineData("ZQ-BODY-7731", "PlainText long", "mcp.email_body_too_long")]
    public async Task SendEmail_WhatTheToolLogsOfARefusedBody_IsTheReasonCodeAndTheCounts(string body, string format, string reasonCode)
    {
        var logger = new RecordingLogger();
        var arguments = Arguments();
        arguments["to"] = new[] { SecretTo };
        arguments["bodyFormat"] = format.Split(' ')[0];
        arguments["body"] = format.EndsWith("long", StringComparison.Ordinal) ? body + new string('x', 100_000) : body;

        var result = await SendEmailTool.RunAsync(
            ArgumentsOf(arguments), _world.CallerContext(), _world.Host.Services.GetRequiredService<ITenantCache>(),
            (_, _, _) => Task.FromResult(SentResponse()), _world.Host.Documents.Object, logger, CancellationToken.None);

        ErrorOf(result).ReasonCode.Should().Be(reasonCode);
        logger.Everything.Should().Contain(reasonCode);
        if (reasonCode == SendEmailTool.BodyReducedReasonCode)
        {
            logger.Everything.Should().Contain("Element=2");
        }

        foreach (var part in new[] { "7731", "leakcheck", "example.test", "xxxx" })
        {
            logger.Everything.Should().NotContain(part);
        }
    }

    // ---- helpers ---------------------------------------------------------------------------------------------------------------------------------

    /// <summary>No authorization probe, no send and nothing under the key.</summary>
    private async Task NothingHappenedAsync(Dictionary<string, object?> arguments)
    {
        _world.Host.Probe.Calls.Should().BeEmpty("the body is judged before the authorization");
        _world.SendCalls.Should().Be(0);
        _world.Host.EmailSender.Sent.Should().BeEmpty();
        (await StoredAsync(KeyOf(arguments))).Should().BeNull("a refused body keeps nothing under the key");
    }

    /// <summary>The body of the one email that went out, which has <paramref name="format"/>; the record holds the same body and format.</summary>
    private string SentBody(BodyFormat format = BodyFormat.HTML)
    {
        var sent = _world.Host.EmailSender.Sent.Should().ContainSingle().Subject.Communication;
        sent.BodyFormat.Should().Be(format);
        StoredRow().GetAttributeValue<string>("sprk_body").Should().Be(sent.Body);
        StoredRow().GetAttributeValue<OptionSetValue>("sprk_bodyformat").Value.Should().Be((int)format);
        return sent.Body;
    }

    private Entity StoredRow() =>
        _world.Host.CreatedRows.Values.Should().ContainSingle(row => row.LogicalName == "sprk_communication").Subject;

    private static JsonElement ReviewOf(CallToolResult result) => result.StructuredContent!.Value.GetProperty("review");

    private static (string, string)[] LinksOf(CallToolResult result) =>
        ReviewOf(result).GetProperty("links").EnumerateArray()
            .Select(link => (link.GetProperty("text").GetString()!, link.GetProperty("target").GetString()!)).ToArray();

    /// <summary>Sends on a thread with a small stack: reading a deeply nested body stops itself there, as it does on a nearly full one.</summary>
    private async Task<CallToolResult> OnASmallStackAsync(Dictionary<string, object?> arguments)
    {
        Task<CallToolResult>? call = null;
        var thread = new Thread(() => call = _world.SendAsync(_world.CallerContext(), arguments), 256 * 1024);
        thread.Start();
        thread.Join();
        return await call!;
    }
}
