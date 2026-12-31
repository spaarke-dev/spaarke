using System.Text;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MimeKit;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Services.Email;
using Sprk.Bff.Api.Services.Office;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Email;

public class EmailParsingTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    [Theory]
    [InlineData("a<script>x < y</script>b", "a|b")]
    [InlineData("a<STYLE type='t'>p{}</Style>b", "a|b")]
    [InlineData("a<script>x</style>y</script>b", "a|b")]
    [InlineData("a<script>x<style>y</style>b", "a<script>x|b")]
    [InlineData("a<script>x</script >b", "a<script>x</script >b")]
    [InlineData("a<script", "a<script")]
    [InlineData("a<", "a<")]
    public void ReplaceHiddenBlocks_RemovesWholeBlocksOnly(string html, string expected) =>
        EmailParsing.ReplaceHiddenBlocks(html, "|").Should().Be(expected);

    [Theory]
    [InlineData("<p>a</p>b<pre>c", "|a|b|c", "a", "b", "c")]
    [InlineData("a < b > c", "a < b > c", "a | c")]
    [InlineData("a<>b", "a<>b", "a<>b")]
    [InlineData("a<p", "a<p", "a<p")]
    [InlineData("<", "<", "<")]
    public void ReplaceTags_ReplacesNamedTagsOrEveryTag(string html, string named, params string[] all)
    {
        EmailParsing.ReplaceTags(html, "|", "p", "div").Should().Be(named);
        EmailParsing.ReplaceTags(html, "|").Should().Be(all.Length == 1 ? all[0] : "|a|b|c");
    }

    // The text is stored and indexed: it must stay what these patterns give.
    [Fact]
    public void EachStep_GivesWhatThePatternItReplacedGives()
    {
        string[] pieces = ["<", ">", "</", "<script", "</script>", "<style>", "</STYLE>", "<Script a='>'>", "<p", "</div>", "<br/>", "/", " ", "a", "\n", "&lt;", "<>"];
        var random = new Random(4986);
        for (var i = 0; i < 20_000; i++)
        {
            var html = string.Concat(Enumerable.Range(0, random.Next(1, 25)).Select(_ => pieces[random.Next(pieces.Length)]));

            EmailParsing.ReplaceHiddenBlocks(html, " ").Should().Be(
                Regex.Replace(html, @"<(script|style)[^>]*>.*?</\1>", " ", RegexOptions.Singleline | RegexOptions.IgnoreCase), html);
            EmailParsing.ReplaceTags(html, "\n", "p", "div").Should().Be(
                Regex.Replace(html, @"</?(p|div)[^>]*>", "\n", RegexOptions.IgnoreCase), html);
            EmailParsing.ReplaceTags(html, " ").Should().Be(Regex.Replace(html, "<[^>]+>", " "), html);
        }
    }

    [Theory]
    [InlineData("<")]
    [InlineData("<p")]
    [InlineData("<script>")]
    [InlineData("<script><style></style>")]
    public async Task ALongBody_IsReadInOnePass(string piece)
    {
        var html = string.Concat(Enumerable.Repeat(piece, 5_000_000 / piece.Length));

        await Task.Run(() =>
        {
            GraphMessageNormalizer.HtmlToPlainText(html);
            EmailParsing.ReplaceTags(html, "\n", "p", "div");
        }).WaitAsync(Limit);
    }

    [Fact]
    public void EveryEmlReader_ReadsTheSamePartsOfADeeplyNestedEmail()
    {
        var eml = NestedEmail(levels: 200);
        var converter = Converter();

        converter.ExtractAttachments(new MemoryStream(eml)).Select(a => a.FileName).Should().Equal("top.txt");
        EmlMimeParts.Read(new MemoryStream(eml)).Select(p => p.FileName).Should().Equal("top.txt");
    }

    [Fact]
    public void EveryEmlReader_ReadsAnEmailNestedAsRealOnesAre()
    {
        var eml = NestedEmail(levels: 20);
        var converter = Converter();

        converter.ExtractAttachments(new MemoryStream(eml)).Select(a => a.FileName).Should().Equal("top.txt", "deep.txt");
        EmlMimeParts.Read(new MemoryStream(eml)).Select(p => p.FileName).Should().Equal("top.txt", "deep.txt");
    }

    [Theory]
    [InlineData(20, 0)]
    [InlineData(200, 1)]
    public void CountUnreadParts_CountsWhatLiesBelowTheLimit(int levels, int expected) =>
        EmailParsing.CountUnreadParts(MimeMessage.Load(EmailParsing.MimeOptions, new MemoryStream(NestedEmail(levels)))).Should().Be(expected);

    [Theory]
    [InlineData("rfc822")]
    [InlineData("global")]
    [InlineData("news")]
    [InlineData("rfc2822")]
    [InlineData("external-body")]
    public void CountUnreadParts_CountsEveryKindOfForwardedMessage(string type)
    {
        MimeEntity body = Attachment("deep.txt");
        for (var i = 0; i < 100; i++)
        {
            body = new MessagePart(type) { Message = new MimeMessage { Subject = "Test", Body = body } };
        }

        using var stream = new MemoryStream();
        new MimeMessage { Subject = "Test", Body = body }.WriteTo(stream);
        stream.Position = 0;

        EmailParsing.CountUnreadParts(MimeMessage.Load(EmailParsing.MimeOptions, stream)).Should().Be(1);
    }

    private static EmailToEmlConverter Converter() => new(
        new HttpClient(),
        Options.Create(new EmailProcessingOptions()),
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Dataverse:ServiceUrl"] = "https://test.crm.dynamics.com" }).Build(),
        new FakeTokenCredential(),
        NullLogger<EmailToEmlConverter>.Instance);

    private static byte[] NestedEmail(int levels)
    {
        MimeEntity body = Attachment("deep.txt");
        for (var i = 0; i < levels; i++)
        {
            body = new Multipart("mixed") { body };
        }

        var message = new MimeMessage { Subject = "Test", Body = new Multipart("mixed") { Attachment("top.txt"), body } };
        using var stream = new MemoryStream();
        message.WriteTo(stream);
        return stream.ToArray();
    }

    private static MimePart Attachment(string name) => new("text", "plain")
    {
        FileName = name,
        ContentDisposition = new ContentDisposition(ContentDisposition.Attachment),
        Content = new MimeContent(new MemoryStream(Encoding.ASCII.GetBytes(name))),
    };
}
