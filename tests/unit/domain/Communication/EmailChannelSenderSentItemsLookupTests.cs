using System.Net;
using System.Text;
using System.Web;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Graph;
using Moq;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Services.Communication.Channels;
using Sprk.Bff.Api.Services.Communication.Models;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Communication;

/// <summary>
/// Ontology task 214 (#2774, DI-150), reshaped by task 243 (D-239): after a send, <see cref="EmailChannelSender"/> reads the just-sent
/// message's Internet-Message-Id from Sent Items. The read now filters on the one-use tag the send carried (a single-value extended
/// property), alone, with <c>$select</c> and <c>$top 1</c> and no <c>$orderby</c>: a filter on an extended property stands alone in
/// every Microsoft Learn example, and the old <c>subject</c> + <c>sentDateTime desc</c> pair needed the InefficientFilter ordering rule
/// that no longer applies. These tests cover the lookup's shape and its must-not-fire controls (a not-found, a Graph error and a
/// system-mail send); the tag itself is covered in <see cref="EmailChannelSenderInternetMessageIdCaptureTests"/>.
/// </summary>
public class EmailChannelSenderSentItemsLookupTests
{
    private const string FoundId = "<found-id@example.test>";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheSentItemsLookup_FiltersOnTheSendTagAlone_AndReturnsTheInternetMessageId(bool userMode)
    {
        var transport = new Transport(Reply.Messages(FoundId));

        var result = await Sender(transport, userMode).SendAsync(Request(userMode, "Budget inquiry"));

        result.ProviderMessageId.Should().Be(FoundId);
        var lookup = transport.Lookups.Should().ContainSingle().Subject;
        lookup.Path.Should().Contain(userMode ? "/me/" : "/users/", "the branch decides which mailbox is read");
        lookup.Path.Should().EndWith("/mailFolders/sentitems/messages");
        lookup.Filter.Should().MatchRegex(
            @"^singleValueExtendedProperties/Any\(ep: ep/id eq 'String \{[0-9a-f-]{36}\} Name SpaarkeSendTag' and ep/value eq '[0-9a-f-]{36}'\)$");
        lookup.Filter.Should().NotContain("subject", "the subject never picks the message");
        lookup.Orderby.Should().BeNull("the filter stands alone, as in every Learn example");
        lookup.Top.Should().Be("1");
        lookup.Select.Should().Be("internetMessageId");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ANotFoundLookup_ReturnsNull_AndTheSendStillSucceeds(bool userMode)
    {
        var transport = new Transport(Reply.Messages());
        var clock = new EmailChannelSenderInternetMessageIdCaptureTests.PacedClock();

        // Task 243: a lookup that finds nothing is repeated (on a fake clock, so the test does not wait), then gives up.
        var result = await clock.RunAsync(Sender(transport, userMode, clock).SendAsync(Request(userMode, "Budget inquiry")));

        result.ProviderMessageId.Should().BeNull();
        result.FromAddress.Should().Be("mailbox@contoso.com");
        transport.Lookups.Should().HaveCount(EmailChannelSender.SentItemsRetryDelays.Length + 1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AGraphErrorOnTheLookup_IsSwallowed_AndTheSendStillSucceeds(bool userMode)
    {
        var transport = new Transport(Reply.Failure(HttpStatusCode.InternalServerError));

        var result = await Sender(transport, userMode).SendAsync(Request(userMode, "Budget inquiry"));

        result.ProviderMessageId.Should().BeNull();
        transport.SendMailRequests.Should().Be(1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ASystemMailSend_StillSkipsTheLookup(bool userMode)
    {
        var transport = new Transport(Reply.Messages(FoundId));
        var request = Request(userMode, "Your invitation");
        request = new ChannelSendRequest
        {
            Communication = new SendCommunicationRequest
            {
                To = ["invitee@example.com"],
                Subject = "Your invitation",
                Body = "<p>body</p>",
                SystemMail = new SystemMailOptions { StoredBody = "<p>stored</p>" },
            },
            FromAddress = request.FromAddress,
            UserMode = userMode,
            HttpContext = request.HttpContext,
            CorrelationId = request.CorrelationId,
        };

        var result = await Sender(transport, userMode).SendAsync(request);

        result.ProviderMessageId.Should().BeNull();
        transport.Lookups.Should().BeEmpty();
    }

    private static EmailChannelSender Sender(Transport transport, bool userMode, TimeProvider? clock = null)
    {
        var client = new GraphServiceClient(new HttpClient(transport));
        var factory = new Mock<IGraphClientFactory>();
        if (userMode)
            factory.Setup(f => f.ForUserAsync(It.IsAny<HttpContext>(), It.IsAny<CancellationToken>())).ReturnsAsync(client);
        else
            factory.Setup(f => f.ForApp()).Returns(client);
        return new EmailChannelSender(factory.Object, NullLogger<EmailChannelSender>.Instance, clock);
    }

    private static ChannelSendRequest Request(bool userMode, string subject) => new()
    {
        Communication = new SendCommunicationRequest { To = ["firm@example.com"], Subject = subject, Body = "Please explain." },
        FromAddress = "mailbox@contoso.com",
        UserMode = userMode,
        HttpContext = userMode ? new DefaultHttpContext() : null,
        CorrelationId = "task-214",
    };

    private sealed record Reply(HttpStatusCode Status, string Body)
    {
        public static Reply Messages(params string[] internetMessageIds) => new(HttpStatusCode.OK,
            "{\"value\":[" + string.Join(",", internetMessageIds.Select(id => "{\"internetMessageId\":\"" + id + "\"}")) + "]}");

        public static Reply Failure(HttpStatusCode status) => new(status, "{}");
    }

    private sealed record Lookup(string Path, string? Filter, string? Orderby, string? Top, string? Select);

    /// <summary>sendMail answers 202; a Sent Items read answers <paramref name="reply"/>.</summary>
    private sealed class Transport(Reply reply) : HttpMessageHandler
    {
        public List<Lookup> Lookups { get; } = new();
        public int SendMailRequests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/sendMail", StringComparison.OrdinalIgnoreCase))
            {
                SendMailRequests++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Accepted));
            }

            var query = HttpUtility.ParseQueryString(request.RequestUri.Query);
            Lookups.Add(new Lookup(path, query["$filter"], query["$orderby"], query["$top"], query["$select"]));
            return Task.FromResult(Json(reply.Status, reply.Body));
        }

        private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
            new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }
}
