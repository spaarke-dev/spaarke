// GitHub #4986: an archived email whose HTML is too complex to show is shown as text. Driven through the response the eml-render
// endpoint builds, with a real .eml; the limits themselves are covered in EmlToHtmlRendererTests.

using System.Text;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using MimeKit;
using Sprk.Bff.Api.Api;
using Sprk.Bff.Api.Services.Communication;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

public sealed class Issue4986_ComplexEmailIsShownAsTextTests
{
    [Theory]
    [InlineData(10, "<p>From the <b>HTML</b></p>")]
    [InlineData(2_000, "<div>From the text part</div>")]
    public async Task TheResponse_HoldsTheHtml_OrTheTextWhenTheHtmlIsTooComplex(int depth, string expected)
    {
        var html = string.Concat(Enumerable.Repeat("<div>", depth)) + "<p>From the <b>HTML</b></p>"
            + string.Concat(Enumerable.Repeat("</div>", depth));
        var message = new MimeMessage
        {
            Subject = "Test",
            Body = new MultipartAlternative
            {
                new TextPart("plain") { Text = "From the text part" },
                new TextPart("html") { Text = html },
            },
        };
        using var eml = new MemoryStream();
        await message.WriteToAsync(eml);
        eml.Position = 0;

        var response = await FileAccessEndpoints.BuildEmlRenderResponseAsync(
            eml, new EmlToHtmlRenderer(), Guid.NewGuid().ToString(), CancellationToken.None);
        var context = new DefaultHttpContext();
        using var body = new MemoryStream();
        context.Response.Body = body;
        await response.ExecuteAsync(context);

        context.Response.StatusCode.Should().Be(StatusCodes.Status200OK);
        context.Response.ContentType.Should().Be("text/html; charset=utf-8");
        Encoding.UTF8.GetString(body.ToArray()).Should().Contain(expected);
    }
}
