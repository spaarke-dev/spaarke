using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Graph.Models.ODataErrors;
using Moq;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Services.Communication.Channels;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Tests.Services.Communication;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

/// <summary>
/// #3903: an unexpected failure of an email send put the exception's text into the ProblemDetails <c>detail</c> returned to the
/// caller (ADR-019: stable codes, no internal detail). On dev that leaked a configuration key name and an upstream 401 message.
/// The detail is now fixed text with the correlation id; the exception stays in the log.
/// MUTATION: restoring <c>$"Unexpected error: {ex.Message}"</c> in <c>EmailChannelSender.MapGraphFailure</c> fails both cases.
/// </summary>
public class Issue3903_SendFailureDetailHidesExceptionTextTests
{
    private const string InternalText = "Communication:Acs:Endpoint must be configured (see task 012)";
    private const string CorrelationId = "issue-3903";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SendAsync_WhenAnUnexpectedErrorOccurs_ReturnsFixedDetailWithTheReference_NeverTheExceptionText(bool userMode)
    {
        var factory = new Mock<IGraphClientFactory>();
        factory.Setup(f => f.ForUserAsync(It.IsAny<HttpContext>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException(InternalText));
        factory.Setup(f => f.ForApp()).Throws(new InvalidOperationException(InternalText));
        var sender = new EmailChannelSender(factory.Object, NullLogger<EmailChannelSender>.Instance, InstantTimeProvider.Instance);

        var act = () => sender.SendAsync(new ChannelSendRequest
        {
            Communication = new SendCommunicationRequest { To = ["firm@example.com"], Subject = "Subject", Body = "Body" },
            FromAddress = "mailbox@contoso.com",
            UserMode = userMode,
            HttpContext = userMode ? new DefaultHttpContext() : null,
            CorrelationId = CorrelationId,
        });

        var failure = (await act.Should().ThrowAsync<SdapProblemException>()).Which;
        failure.Code.Should().Be("GRAPH_SEND_FAILED");
        failure.Detail.Should().NotContain("Communication:Acs", "configuration names never reach the caller")
            .And.NotContain(InternalText)
            .And.Contain(CorrelationId, "the caller can quote the reference that finds the logged exception");
    }

    /// <summary>
    /// #4505: a Graph error's own text stays out of the detail too; the error code and the status still say what happened.
    /// MUTATION: restoring <c>odata.Error?.Message</c> in the detail fails both cases.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SendAsync_WhenGraphRefuses_ReturnsFixedDetailWithTheReferenceAndGraphsCode_NeverGraphsText(bool userMode)
    {
        const string graphText = "Mailbox partner@contoso.com is not allowed for tenant 1f2e";
        var refusal = new ODataError
        {
            ResponseStatusCode = StatusCodes.Status403Forbidden,
            Error = new MainError { Code = "ErrorSendAsDenied", Message = graphText },
        };
        var factory = new Mock<IGraphClientFactory>();
        factory.Setup(f => f.ForUserAsync(It.IsAny<HttpContext>(), It.IsAny<CancellationToken>())).ThrowsAsync(refusal);
        factory.Setup(f => f.ForApp()).Throws(refusal);
        var sender = new EmailChannelSender(factory.Object, NullLogger<EmailChannelSender>.Instance, InstantTimeProvider.Instance);

        var act = () => sender.SendAsync(new ChannelSendRequest
        {
            Communication = new SendCommunicationRequest { To = ["firm@example.com"], Subject = "Subject", Body = "Body" },
            FromAddress = "mailbox@contoso.com",
            UserMode = userMode,
            HttpContext = userMode ? new DefaultHttpContext() : null,
            CorrelationId = CorrelationId,
        });

        var failure = (await act.Should().ThrowAsync<SdapProblemException>()).Which;
        failure.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
        failure.Detail.Should().Be($"The email was not sent: the mail service refused it. Reference: {CorrelationId}");
        failure.Extensions!["graphErrorCode"].Should().Be("ErrorSendAsDenied");
    }
}
