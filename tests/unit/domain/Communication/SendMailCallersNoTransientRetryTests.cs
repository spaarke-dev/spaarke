using System.Net;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Graph;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Infrastructure.Http;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Models;
using Xunit;
using DataverseEntity = Microsoft.Xrm.Sdk.Entity;

namespace Sprk.Bff.Api.Tests.Services.Communication;

/// <summary>
/// Ontology task 212 (#2779, DI-153): the mailbox verification email marks its send with
/// <see cref="NoTransientRetryOption"/>. <c>sendMail</c> is not idempotent: after a 5xx or a 408 Graph may already have delivered
/// the message, so production's <see cref="GraphHttpMessageHandler"/> must send it ONCE and retry only a 429 (Graph did not
/// process a throttled request). Each test drives the real code through the real handler over a fake transport.
/// MUTATION: removing <c>rc =&gt; rc.Options.Add(sendOption)</c> from it sends it four times after a 503.
/// </summary>
public class SendMailCallersNoTransientRetryTests
{
    private const int Retries = 3;

    // --- mailbox verification email -----------------------------------------------------------------------------

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.RequestTimeout)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task Verification_A5xxOr408OnSendMail_IsSentOnce_AndTheAccountFails(HttpStatusCode status)
    {
        var transport = new Transport(status);

        var result = await Verify(transport);

        transport.SendMailRequests.Should().Be(1, "a verification message must not reach the mailbox up to four times");
        result.Status.Should().Be(VerificationStatus.Failed);
        result.SendCapabilityVerified.Should().BeFalse();
        result.FailureReason.Should().StartWith("Send test failed");
    }

    [Fact]
    public async Task Verification_A429OnSendMail_IsRetried_AndThenVerifies()
    {
        var transport = new Transport(HttpStatusCode.TooManyRequests, HttpStatusCode.Accepted);

        var result = await Verify(transport);

        transport.SendMailRequests.Should().Be(2, "Graph did not process a throttled send, so it is sent again");
        result.Status.Should().Be(VerificationStatus.Verified);
    }

    [Fact]
    public async Task Verification_ASuccess_SendsOnce_AndVerifies()
    {
        var transport = new Transport(HttpStatusCode.Accepted);

        var result = await Verify(transport);

        transport.SendMailRequests.Should().Be(1);
        result.Status.Should().Be(VerificationStatus.Verified);
        result.SendCapabilityVerified.Should().BeTrue();
    }

    // --- harness ------------------------------------------------------------------------------------------------

    private static GraphServiceClient Client(Transport transport)
    {
        var options = new GraphResilienceOptions
        {
            RetryCount = Retries,
            RetryBackoffSeconds = 0,
            HonorRetryAfterHeader = false,
            TimeoutSeconds = 30,
            CircuitBreakerFailureThreshold = 100,
        };
        var handler = new GraphHttpMessageHandler(NullLogger<GraphHttpMessageHandler>.Instance, Options.Create(options)) { InnerHandler = transport };
        return new GraphServiceClient(new HttpClient(handler));
    }

    private static async Task<VerificationResult> Verify(Transport transport)
    {
        var accountId = Guid.NewGuid();
        var account = new DataverseEntity("sprk_communicationaccount") { Id = accountId };
        account["sprk_emailaddress"] = "shared@contoso.com";
        account["sprk_name"] = "Shared Mailbox";
        account["sprk_sendenabled"] = true;
        account["sprk_receiveenabled"] = false;
        account["sprk_accounttype"] = new Microsoft.Xrm.Sdk.OptionSetValue(100000000);

        var dataverse = new Mock<IDataverseService>();
        dataverse.Setup(d => d.RetrieveAsync("sprk_communicationaccount", accountId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(account);
        dataverse.Setup(d => d.UpdateAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var accountService = new CommunicationAccountService(
            dataverse.Object, dataverse.Object,
            new Mock<Microsoft.Extensions.Caching.Distributed.IDistributedCache>().Object,
            NullLogger<CommunicationAccountService>.Instance);

        var factory = new Mock<IGraphClientFactory>();
        factory.Setup(f => f.ForApp()).Returns(Client(transport));

        var service = new MailboxVerificationService(
            factory.Object,
            dataverse.Object,
            accountService,
            Options.Create(new CommunicationOptions { WebhookNotificationUrl = "https://localhost/api/webhooks/graph", WebhookClientState = "test-client-state" }),
            NullLogger<MailboxVerificationService>.Instance);

        return await service.VerifyAsync(accountId);
    }

    /// <summary>Answers each sendMail with the next status (the last repeats).</summary>
    private sealed class Transport(params HttpStatusCode[] statuses) : HttpMessageHandler
    {
        public int SendMailRequests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (!request.RequestUri!.AbsolutePath.EndsWith("/sendMail", StringComparison.OrdinalIgnoreCase))
                return Task.FromResult(Json(HttpStatusCode.OK, """{"value":[]}"""));

            var status = statuses[Math.Min(SendMailRequests, statuses.Length - 1)];
            SendMailRequests++;
            return Task.FromResult((int)status < 300
                ? new HttpResponseMessage(status)
                : Json(status, """{"error":{"code":"Failed","message":"send failed"}}"""));
        }

        private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
            new(status) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") };
    }
}
