using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Sprk.Bff.Api.Api.ExternalAccess;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Communication.Engine.Rungs;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Communication.Tracking;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Communication;

/// <summary>
/// <see cref="PortalMessageText"/>: the portal shows a message without its filing reference. References come from the REAL
/// signer (fixed key, no Key Vault), so a change of the reference's shape fails here.
/// </summary>
public sealed class PortalMessageTextTests
{
    private const string Footer = "This message is filed with Spaarke regarding Acme v Beta. Ref: ";
    private static readonly Guid RecordId = Guid.Parse("11111111-2222-3333-4444-555555555555");
    private static readonly DateTimeOffset Issued = new(2026, 8, 6, 12, 0, 0, TimeSpan.Zero);
    private static readonly FixedKeySigner Signer = new();
    private static readonly string Reference = Sign("sprk_matter");

    private sealed class FixedKeySigner() : TrackingTokenSigner(
        credential: null!,
        options: Mock.Of<IOptionsMonitor<TrackingFooterOptions>>(m => m.CurrentValue == new TrackingFooterOptions()),
        configuration: new ConfigurationBuilder().Build(),
        logger: NullLogger<TrackingTokenSigner>.Instance)
    {
        protected override Task<byte[]?> ResolveSigningKeyAsync(string? tenantId, CancellationToken ct) =>
            Task.FromResult<byte[]?>(Enumerable.Range(1, 32).Select(i => (byte)i).ToArray());
    }

    private static string Sign(string type, string? tenant = null) =>
        Signer.SignAsync(type, RecordId, tenant, Issued).GetAwaiter().GetResult()!;

    private static string? Text(string? text) => PortalMessageText.WithoutReference(text, html: false);

    private static string? Html(string? text) => PortalMessageText.WithoutReference(text, html: true);

    private static string HtmlFooter(string reference) =>
        $"<p style=\"{CommunicationService.HtmlFooterStyle}\">{Footer}{reference}</p>";

    [Theory]
    [InlineData("sprk_matter", null)]
    [InlineData("sprk_project", "tenant-1")]
    [InlineData("account", null)]
    public void EveryReferenceTheSignerMakes_StartsWithTheKnownShape(string type, string? tenant) =>
        Sign(type, tenant).Should().StartWith(PortalMessageText.ReferenceStart);

    // ── plain text ──

    [Fact]
    public void Text_TheWholeFooterGoes_WithItsDivider() =>
        Text($"Hello,\r\nplease read this.\r\n\n\n---\n{Footer}{Reference}").Should().Be("Hello,\r\nplease read this.");

    [Fact]
    public void Text_AnotherWording_IsRemovedToo() =>
        Text($"Hello\n\n---\nDossier Acme v Beta / {Reference} / keep this line").Should().Be("Hello");

    [Fact]
    public void Text_QuotedCopies_AreAllRemoved_AndTheRestStays()
    {
        var text = $"Thanks.\n\nOn Monday Pat wrote:\n> Hello\n>\n> ---\n> {Footer}{Reference}\n>\n>> Older mail\n>>\n>> ---\n>> {Footer}{Sign("sprk_project")}\n\nEnd";

        Text(text).Should().Be("Thanks.\n\nOn Monday Pat wrote:\n> Hello\n>\n>\n>> Older mail\n>>\n\nEnd");
    }

    [Fact]
    public void Text_AFooterWrappedByAMailProgram_GoesWithTheRecordName()
    {
        var name = "The Very Long Name Of A Matter That Does Not Fit On One Line Of A Mail";
        var text = $"Hello\n\nThis message is filed with Spaarke regarding {name}\nAcme v Beta. Ref:\n{Reference}\n\nBye";

        Text(text).Should().Be("Hello\n\n\nBye");
    }

    [Theory]
    [InlineData(10)]
    [InlineData(76)]
    [InlineData(200)]
    public void Text_AReferenceBrokenOverLines_LeavesNothingBehind(int at)
    {
        var text = $"Hello\n\n> ---\n> {Footer}{Reference[..at]}\n> {Reference[at..]}\n\nBye";

        Text(text).Should().Be("Hello\n\n\nBye");
    }

    [Fact]
    public void Text_AShortLineJustAboveTheFooter_IsKept() =>
        Text($"Regards,\nBob\n{Footer}{Reference}").Should().Be("Regards,\nBob");

    [Fact]
    public void Text_AllOnOneLongLine_KeepsTheMessage_AndLosesTheFooter()
    {
        var message = string.Concat(Enumerable.Repeat("word ", 300));

        Text($"{message}--- {Footer}{Reference} {message}end").Should().Be($"{message.TrimEnd()} {message}end");
    }

    [Fact]
    public void Text_AReferenceCutShort_IsRemoved() =>
        Text($"Hello\n\n---\n{Footer}{Reference[..60]}").Should().Be("Hello");

    // ── HTML ──

    [Fact]
    public void Html_TheFooterParagraphGoes_AndTheRestStays() =>
        Html($"<div><p>Hello <b>Pat</b></p>\n{HtmlFooter(Reference)}</div>").Should().Be("<div><p>Hello <b>Pat</b></p>\n</div>");

    [Fact]
    public void Html_QuotedCopies_AreAllRemoved()
    {
        var result = Html($"<p>Thanks</p><blockquote><p>Hello</p>{HtmlFooter(Reference)}<blockquote><p>Older</p>{HtmlFooter(Sign("sprk_project"))}</blockquote></blockquote>");

        result.Should().Be("<p>Thanks</p><blockquote><p>Hello</p><blockquote><p>Older</p></blockquote></blockquote>");
    }

    [Theory]
    [InlineData("<wbr>")]
    [InlineData("</span><span>")]
    [InlineData("&#8203;")]
    [InlineData("&shy;")]
    public void Html_AReferenceSplitByMarkup_LeavesNothingBehind(string between)
    {
        var split = $"{Reference[..12]}{between}{Reference[12..90]}{between}{Reference[90..]}";

        Html($"<p>Hello</p><p><span>{Footer}{split}</span></p>").Should().Be("<p>Hello</p>");
    }

    [Fact]
    public void Html_AFooterWrittenWithLineBreaks_GoesWithItsDivider()
    {
        var result = Html($"<div>Hello<br><br>---<br>{Footer}<br>{Reference}<br><br>Bye</div>");

        result.Should().Contain("Hello").And.Contain("Bye").And.NotContain("Acme").And.NotContain("Ref:").And.NotContain("---");
    }

    [Fact]
    public void Html_InPreformattedText_OnlyTheFooterGoes() =>
        Html($"<pre>Hello\nthere\n\n---\n{Footer}{Reference}\n\nBye</pre>").Should()
            .Contain("Hello\nthere").And.Contain("Bye").And.NotContain("Acme").And.NotContain("eyJ");

    [Fact]
    public void Html_AttributesAndComments_CarryNoReference()
    {
        var result = Html($"<p title=\"{Reference}\">Hello</p><!-- {Reference} --><a href=\"https://example.com/?r={Reference}\">site</a><template>{Reference}</template>");

        result.Should().Be("<p title=\"\">Hello</p><a href=\"\">site</a>");
    }

    // ── a footer in more than one piece, and another wording ──

    [Theory]
    [InlineData("Ref: {0}\nThis message is filed with Spaarke regarding Acme v Beta.")]
    [InlineData("Filed regarding Acme v Beta\nRef: {0}")]
    [InlineData("Dossier\nAcme v Beta\nRef: {0}\nAcme v Beta")]
    [InlineData("Ref {0}\nAcme v Beta")]
    public void Text_EveryLineOfTheFooterGoes(string footer)
    {
        Text($"Hello,\nplease read.\n\n---\n{string.Format(footer, Reference)}\n\nBye").Should().Be("Hello,\nplease read.\n\n\nBye");
        Html($"<div>Hello<br><br>---<br>{string.Format(footer, Reference).Replace("\n", "<br>")}<br><br>Bye</div>")
            .Should().Contain("Hello").And.Contain("Bye").And.NotContain("Acme").And.NotContain("eyJ").And.NotContain("Ref");
    }

    [Theory]
    [InlineData(20)]
    [InlineData(35)]
    [InlineData(60)]
    [InlineData(72)]
    [InlineData(78)]
    public void Text_TheStandardFooter_WrappedAtAnyWidth_GoesExactly(int width)
    {
        foreach (var mark in new[] { "", "> ", "» " })
        {
            var wrapped = new List<string> { mark };
            foreach (var word in $"Please pay the retainer before Friday noon. {Footer}{Reference}".Split(' '))
            {
                if (wrapped[^1].Length + word.Length > width && wrapped[^1] != mark)
                    wrapped.Add(mark);
                wrapped[^1] += wrapped[^1] == mark ? word : " " + word;
            }

            var result = Text(string.Join("\n", wrapped) + "\n\nBye")!;

            string.Join(" ", result.Split('\n').Select(l => l.TrimStart('>', '»', ' ')).Where(l => l.Length > 0))
                .Should().Be("Please pay the retainer before Friday noon. Bye");
        }
    }

    [Theory]
    [InlineData("=\n", 7)]
    [InlineData("=\r\n", 70)]
    [InlineData("\n> ", 5)]
    [InlineData(" ", 9)]
    public void Text_AReferenceInManyPieces_LeavesNothingBehind(string between, int size)
    {
        var broken = string.Join(between, Reference.Chunk(size).Select(c => new string(c)));

        Text($"Hello\n\n---\n{Footer}{broken}\n\nBye").Should().Be("Hello\n\n\nBye");
    }

    [Theory]
    [InlineData("<p class=\"MsoPlainText\">Hello</p><p class=\"MsoPlainText\">&nbsp;</p><p class=\"MsoPlainText\">Filed regarding Acme v Beta</p><p class=\"MsoPlainText\">Ref: {0}</p>")]
    [InlineData("<p>Hello</p><table><tr><td>Filed regarding Acme v Beta</td><td>Ref: {0}</td></tr></table>")]
    [InlineData("<p>Hello</p><div><div>This message is filed with Spaarke regarding Acme v Beta.</div><div>Ref: {0}</div></div>")]
    [InlineData("<p>Hello</p><p>This message is filed with Spaarke regarding Acme v Beta.</p><p>Ref: {0}</p>")]
    [InlineData("<p>Hello</p><p>Filed regarding <nobr>Acme v Beta</nobr> <img src=\"x\"> Ref: {0}</p>")]
    [InlineData("<p>Hello</p><p>Ref: {0}<br>Filed regarding Acme v Beta</p>")]
    public void Html_AFooterSplitOverElements_IsRemoved(string html)
    {
        foreach (var reference in new[] { Reference, Reference[..15] + "\n " + Reference[15..], Reference.Insert(100, "</span><wbr><span>") })
        {
            Html(string.Format(html, reference)).Should()
                .Contain("Hello").And.NotContain("Acme").And.NotContain("Ref").And.NotContain(Reference[^20..]).And.NotContain("eyJ");
        }
    }

    [Fact]
    public void Html_AReferenceSplitOverDivs_LeavesNothingBehind() =>
        Html($"<p>Hello</p><div>{Footer}{Reference[..11]}</div><div>{Reference[11..90]}</div><div>{Reference[90..]}</div><p>Bye</p>")
            .Should().Be("<p>Hello</p><p>Bye</p>");

    // ── the message's own text stays ──

    [Fact]
    public void Text_LongLinesDirectlyAboveTheStandardFooter_AreKept()
    {
        const string own = "Hi Pat,\nPlease send the signed engagement letter before Friday noon.\nThe retainer is 25,000 and must arrive in the trust account.";

        Text($"{own}\n{Footer}{Reference}").Should().Be(own);
        Html($"<div>{own.Replace("\n", "<br>")}<br>{Footer}{Reference}</div>").Should().Contain("trust account.").And.NotContain("Acme");
    }

    [Fact]
    public void TextInTheSameParagraph_BeforeAndAfterTheStandardFooter_IsKept()
    {
        Html($"<p>The retainer is 25,000. {Footer}{Reference} I agree, go ahead.</p>").Should().Be("<p>The retainer is 25,000.  I agree, go ahead.</p>");
        Text($"The retainer is 25,000. {Footer}{Reference} I agree, go ahead.").Should().Be("The retainer is 25,000.  I agree, go ahead.");
    }

    [Fact]
    public void ALinkThatCarriesAReference_GoesAlone() =>
        Text($"See https://nam.safelinks.example/?url=https%3A%2F%2Fa.b%2F{Reference}&data=05 for the draft").Should().Be("See  for the draft");

    [Fact]
    public void Text_AfterAReferenceCutShort_TheNextLinesAreKept() =>
        Text($"Hello\n\n---\n{Footer}{Reference[..40]}\nThanks\nPat").Should().Be("Hello\n\nThanks\nPat");

    // ── a missing or wrong format, size and failure ──

    [Fact]
    public void AWrongFormat_LosesTheFooterOnly()
    {
        Text($"<html><body><p>Hello</p>{HtmlFooter(Reference)}</body></html>").Should().Be("<html><body><p>Hello</p></body></html>");
        Html($"Hello Pat,\nplease read.\n\n---\nDossier Acme v Beta {Reference}").Should().Contain("please read.").And.NotContain("Acme").And.NotContain("---");
    }

    [Theory]
    [InlineData("&#101;yJ")]
    [InlineData("&#x65;yJ")]
    [InlineData("e\u200Ey\u200FJ")]
    [InlineData("e<b></b>yJ")]
    public void Html_AnEncodedOrSplitBeginning_HidesNothing(string beginning) =>
        Html($"<p>Hello</p><p>{Footer}{beginning}{Reference[3..]}</p>").Should().Be("<p>Hello</p>");

    [Theory]
    [InlineData("<p>Hello</p><a href=\"https://a.b/?r={0}")]
    [InlineData("<!DOCTYPE html PUBLIC \"{0}\"><p>Hello</p>")]
    [InlineData("<p>Hello</p><iframe srcdoc=\"{1}<b>{2}</b>\"></iframe>")]
    [InlineData("<p>Hello</p><style>{0}</style><title>{0}</title><textarea>{0}</textarea><script>{0}</script>")]
    [InlineData("<p>Hello</p><!-- {0}")]
    public void Html_NoPartOfTheSourceKeepsAReference(string html)
    {
        var result = Html(string.Format(html, Reference, Reference[..12], Reference[12..]))!;

        result.Should().Contain("<p>Hello</p>").And.NotContain("eyJ").And.NotContain(Reference[^20..]);
    }

    [Theory]
    [InlineData("<p>{0}</p><TD Class=x>Kept &amp; <b>bold</b>&nbsp;&lt;tag&gt;</TD>\r\n<!-- c -->", "<TD Class=x>Kept &amp; <b>bold</b>&nbsp;&lt;tag&gt;</TD>\r\n<!-- c -->")]
    [InlineData("<td>{0}</td><td>Approved by Pat</td>", "<td></td><td>Approved by Pat</td>")]
    [InlineData("<p>{0}<span>Next</span></p>", "<p><span>Next</span></p>")]
    [InlineData("<p>{0}<img src=x></p>", "<p><img src=x></p>")]
    public void Html_AroundTheStandardFooter_EveryCharacterIsKept(string html, string expected) =>
        Html(html.Replace("{0}", Footer + Reference)).Should().Be(expected);

    [Theory]
    [InlineData("<div>This message is filed with Spaarke regarding Acme v Beta.<br><br>Ref: {0}</div>")]
    [InlineData("Hello <pat@example.com>, Hello\n\n---\nDossier Acme v Beta {0}")]
    [InlineData("<div style=\"white-space:pre-wrap\">Hello\n\n---\nDossier Acme v Beta {0}</div>")]
    [InlineData("<p>Hello</p><p>Dossier Acme v Beta<br>Reference number: {0}</p>")]
    public void Html_TheRecordNameGoes_AndTheTextBeforeIt_Stays(string html)
    {
        var result = Html(string.Format(html, Reference))!;

        result.Should().NotContain("Acme").And.NotContain("eyJ");
        if (html.Contains("Hello"))
            result.Should().Contain("Hello");
    }

    [Theory]
    [InlineData("Reference number: {0} Dossier Acme v Beta")]
    [InlineData("Filed with Spaarke. Ref: {0}. Dossier Acme v Beta")]
    [InlineData("Filed under Acme v Beta in our records. Reference {0}")]
    public void Text_AnotherWording_WrappedWithoutADivider_LosesTheRecordName(string footer)
    {
        foreach (var width in new[] { 60, 72, 78 })
        {
            var wrapped = new List<string> { "" };
            foreach (var word in string.Format(footer, Reference).Split(' '))
            {
                if (wrapped[^1].Length + word.Length > width && wrapped[^1].Length > 0)
                    wrapped.Add("");
                wrapped[^1] += wrapped[^1].Length == 0 ? word : " " + word;
            }

            Text($"> Hello\n>\n{string.Join("\n", wrapped.Select(l => "> " + l))}\n\nBye").Should().Be("> Hello\n>\n\nBye");
        }
    }

    [Theory]
    [InlineData("eyJ<br>", "")]
    [InlineData("<p>x</p>", "{0}")]
    [InlineData("{0}<br>", "")]
    [InlineData("<pre>{0}\n</pre>", "")]
    [InlineData("<b>", "{0}")]
    [InlineData("{0} ", "")]
    [InlineData("<p><b i=1>", "{0}")]
    [InlineData("<div>", "{0}")]
    [InlineData("<!--", "{0}")]
    [InlineData("<a x='", "{0}")]
    [InlineData("<style>", "{0}")]
    [InlineData("&", "{0}")]
    [InlineData("x>-", "<!--{0}")]
    [InlineData("{0},", "<p title='")]
    public void AHostileBody_TenTimesTheLargestSize_IsDoneInTime(string unit, string end)
    {
        unit = unit.Replace("{0}", Reference);
        var body = string.Concat(Enumerable.Repeat(unit, 1_000_000 / unit.Length)) + end.Replace("{0}", Reference);
        var watch = System.Diagnostics.Stopwatch.StartNew();

        Html(body).Should().NotContain(PortalMessageText.ReferenceStart);
        Text(body).Should().NotContain(PortalMessageText.ReferenceStart);

        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(10), "a slow machine takes a second; a quadratic walk takes minutes");
    }

    [Fact]
    public void MoreReferencesThanAMessageCanHold_AreNeverReturnedAsTheyAre()
    {
        var many = string.Concat(Enumerable.Repeat(PortalMessageText.ReferenceStart + ", ", PortalMessageText.MaxReferences + 1));

        Text(many).Should().Be(PortalMessageText.Unavailable);
        Html($"<p>{many}</p>").Should().Be(PortalMessageText.Unavailable);
        Html($"<p title=\"{many}\">Hello</p>").Should().Be(PortalMessageText.Unavailable);
    }

    [Theory]
    [InlineData("<p>A</p><!--{0} <img src=x> --><p>B</p>", "<p>A</p><p>B</p>")]
    [InlineData("<!-- {0}--><p>B</p>", "<p>B</p>")]
    [InlineData("<!--><p>{1}</p><!-- x --><p>B</p>", "<!--><!-- x --><p>B</p>")]
    [InlineData("<!--- x --!><p>{1}</p><p>B</p>", "<!--- x --!><p>B</p>")]
    public void Html_Comments_HideNothing_AndGoWhole(string html, string expected) =>
        Html(html.Replace("{0}", Reference).Replace("{1}", Footer + Reference)).Should().Be(expected);

    // ── must not fire ──

    [Fact]
    public void ASignInToken_IsAnotherLongString_AndIsKept()
    {
        static string Part(string text) => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(text)).TrimEnd('=');
        var token = $"{Part("{\"alg\":\"none\"}")}.{Part("{\"sub\":\"1234567890\"}")}.{new string('s', 43)} ";

        Text(token).Should().Be(token);
        Html(token).Should().Be(token);
    }

    [Fact]
    public void Html_DeepOrWithATemplate_ButWithoutAReference_IsReturnedCharacterForCharacter()
    {
        var deep = string.Concat(Enumerable.Repeat("<DIV>", 1000)) + "eyJhbGciOiJIUzI1NiJ9";

        Html(deep).Should().Be(deep);
        Html("<P>Hi<template>x</template> eyJhbGciOi").Should().Be("<P>Hi<template>x</template> eyJhbGciOi");
    }


    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Hello\r\n\r\n---\r\nBob  \r\n")]
    [InlineData("This message is filed with Spaarke regarding Acme v Beta.")]
    [InlineData("https://example.com/files/0123456789abcdef0123456789abcdef.0123456789abcdef0123456789abcdef")]
    [InlineData("<P>Hello <b>unclosed & <!-- eyJ --> text\n")]
    public void AMessageWithoutAReference_IsReturnedCharacterForCharacter(string? text)
    {
        Text(text).Should().Be(text);
        Html(text).Should().Be(text);
    }

    // ── the portal's answer and the filing of replies ──

    [Theory]
    [InlineData(BodyFormat.PlainText)]
    [InlineData(BodyFormat.HTML)]
    public async Task ThePortalAnswerHasNoReference_WhileTheStoredTextStillFilesAReply(BodyFormat format)
    {
        var stored = format == BodyFormat.HTML ? $"<p>Hello</p>{HtmlFooter(Reference)}" : $"Hello\n\n---\n{Footer}{Reference}";
        var message = new ThreadMessageDto(
            MessageId: Guid.NewGuid(), Body: stored, BodyFormat: (int)format, CommunicationType: null, From: null,
            Subject: $"Budget {Reference}", To: [], Direction: null, SentBy: null, SentByName: null, SentAt: null, CreatedOn: null,
            InReplyTo: null, Privilege: 0, IsInternalOnly: false, IsPrivate: false, Attachments: []);

        var answer = ExternalMessageEndpoints.ToExternalDto(message, new CallerPrincipal { Plane = CallerPrincipalPlane.CiamContact, ContactId = Guid.NewGuid(), ProjectAccess = [] });

        answer.SprkBody.Should().Be(format == BodyFormat.HTML ? "<p>Hello</p>" : "Hello");
        answer.SprkSubject.Should().BeEmpty("a subject has one line; it goes with the reference");
        ExternalMessageEndpoints.ToExternalDto(message with { Subject = "Budget" }, new CallerPrincipal { Plane = CallerPrincipalPlane.CiamContact, ContactId = Guid.NewGuid(), ProjectAccess = [] })
            .SprkSubject.Should().Be("Budget");
        message.Body.Should().Be(stored);

        var matches = await new TrackingTokenRung(Signer, NullLogger<TrackingTokenRung>.Instance).EvaluateAsync(
            new NormalizedMessage { Direction = CommunicationDirection.Incoming, BodyHtml = message.Body },
            new AssociationContext(), CancellationToken.None);
        matches.Should().ContainSingle().Which.Target!.Id.Should().Be(RecordId);
    }
}
