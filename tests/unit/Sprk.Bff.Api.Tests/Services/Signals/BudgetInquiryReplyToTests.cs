using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Graph;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Channels;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Signals.Actions;
using Sprk.Bff.Api.Tests.Services.Communication;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Signals;

/// <summary>
/// DI-195 (#3617): a budget inquiry is sent as the signed-in user, so the firm's reply lands in that user's mailbox. Inbound capture reads only
/// the receive-enabled communication accounts, so a sender who is not one of them never gets the reply filed. The inquiry's send adds the
/// first shared receive-enabled mailbox to Reply-To (the sender stays first), or flags the send when there is none. Never blocks the send.
/// </summary>
public class BudgetInquiryReplyToTests
{
    private const string Sender = "sender@example.com";
    private const string Shared = "shared-intake@example.com";
    private static readonly Guid Matter = Guid.Parse("00000000-0000-4000-8000-0000000000a1");
    private static readonly Guid ServiceRequest = Guid.Parse("00000000-0000-4000-8000-0000000000a2");

    private const int SharedType = 100000000;
    private const int ServiceType = 100000001;
    private const int UserType = 100000002;

    private static ClaimsPrincipal User(string? email) =>
        new(new ClaimsIdentity(email is null ? [] : [new Claim("preferred_username", email)], "test"));

    private static CommunicationAccountService Accounts(IEnumerable<(string Address, int Type)> receiving, Exception? fault = null)
    {
        var dataverse = new Mock<ICommunicationDataverseService>();
        dataverse
            .Setup(d => d.QueryCommunicationAccountsAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(() => fault is not null
                ? Task.FromException<Entity[]>(fault)
                : Task.FromResult(receiving.Select(a => new Entity("sprk_communicationaccount", Guid.NewGuid())
                {
                    ["sprk_emailaddress"] = a.Address,
                    ["sprk_name"] = a.Address,
                    ["sprk_receiveenabled"] = true,
                    ["sprk_accounttype"] = new OptionSetValue(a.Type),
                }).ToArray()));
        return new CommunicationAccountService(
            dataverse.Object, Mock.Of<IGenericEntityService>(), Mock.Of<Microsoft.Extensions.Caching.Distributed.IDistributedCache>(),
            NullLogger<CommunicationAccountService>.Instance);
    }

    private static InquiryEmailSender Sut(CommunicationAccountService? accounts, ILogger<InquiryEmailSender>? logger = null) =>
        new(null!, new HttpContextAccessor(), null, accounts, logger);

    private static Task<InquiryReplyRouting> Resolve(InquiryEmailSender sut, string? sender = Sender, CancellationToken ct = default) =>
        sut.ResolveReplyRoutingAsync(User(sender), Matter, ServiceRequest, ct);

    // ---------------------------------------------------------------------------------------------------------------------------------
    // The inquiry send's routing
    // ---------------------------------------------------------------------------------------------------------------------------------

    [Fact(DisplayName = "DI-195: a sender whose mailbox is collected gets no Reply-To and no flag")]
    public async Task SenderCollected_NoReplyTo_NotFlagged()
    {
        var routing = await Resolve(Sut(Accounts([(Sender, UserType), (Shared, SharedType)])));

        routing.ReplyTo.Should().BeNull();
        routing.RepliesNotTracked.Should().BeFalse();
    }

    [Fact(DisplayName = "DI-195: a sender who is not collected, with a shared receive mailbox, gets Reply-To = sender then shared")]
    public async Task SenderNotCollected_SharedAccount_ReplyToIsSenderThenShared()
    {
        var routing = await Resolve(Sut(Accounts([(Shared, SharedType)])));

        routing.ReplyTo.Should().Equal(Sender, Shared);
        routing.RepliesNotTracked.Should().BeFalse();
    }

    [Fact(DisplayName = "DI-195: a sender who is not collected, with only user and service accounts, gets no Reply-To and is flagged")]
    public async Task SenderNotCollected_OnlyUserAndServiceAccounts_FlaggedNoReplyTo()
    {
        var routing = await Resolve(Sut(Accounts([("svc@example.com", ServiceType), ("other-user@example.com", UserType)])));

        routing.ReplyTo.Should().BeNull();
        routing.RepliesNotTracked.Should().BeTrue();
    }

    [Fact(DisplayName = "DI-195: no receive-enabled account at all is flagged")]
    public async Task NoReceiveAccounts_Flagged()
    {
        var routing = await Resolve(Sut(Accounts([])));

        routing.ReplyTo.Should().BeNull();
        routing.RepliesNotTracked.Should().BeTrue();
    }

    [Fact(DisplayName = "DI-195: a failing accounts query never blocks the send: no Reply-To, not flagged, a warning is logged")]
    public async Task AccountsQueryFaults_SendProceeds_NoReplyTo_NotFlagged()
    {
        var logger = new CapturingLogger();

        var routing = await Resolve(Sut(Accounts([], fault: new InvalidOperationException("dataverse down")), logger));

        routing.ReplyTo.Should().BeNull();
        routing.RepliesNotTracked.Should().BeFalse();
        logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning);
    }

    [Fact(DisplayName = "DI-195: the caller's own cancellation is not swallowed")]
    public async Task CallerCancellation_Propagates()
    {
        using var cts = new CancellationTokenSource();
        var accounts = Accounts([], fault: new OperationCanceledException(cts.Token));
        cts.Cancel();

        var act = () => Resolve(Sut(accounts), ct: cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact(DisplayName = "DI-195: several shared accounts: the first by address (any case) is the intake, whatever the query order")]
    public async Task SeveralSharedAccounts_PicksDeterministically()
    {
        var one = await Resolve(Sut(Accounts([("b-intake@example.com", SharedType), ("A-intake@example.com", SharedType), ("c-intake@example.com", SharedType)])));
        var other = await Resolve(Sut(Accounts([("c-intake@example.com", SharedType), ("A-intake@example.com", SharedType), ("b-intake@example.com", SharedType)])));

        one.ReplyTo.Should().Equal(Sender, "A-intake@example.com");
        other.ReplyTo.Should().Equal(one.ReplyTo);
    }

    [Fact(DisplayName = "DI-195: a user or service account is never the intake, even when it sorts first")]
    public async Task OnlySharedAccountsCanBeTheIntake()
    {
        var routing = await Resolve(Sut(Accounts([("a-user@example.com", UserType), ("b-service@example.com", ServiceType), (Shared, SharedType)])));

        routing.ReplyTo.Should().Equal(Sender, Shared);
    }

    [Fact(DisplayName = "DI-195: the sender equal to the shared account in another case is collected: no Reply-To, no flag")]
    public async Task SenderEqualsTheOnlySharedAccount_DifferentCase_IsCollected()
    {
        var routing = await Resolve(Sut(Accounts([("SHARED-Intake@Example.com", SharedType)]), null), sender: "shared-intake@example.com");

        routing.ReplyTo.Should().BeNull();
        routing.RepliesNotTracked.Should().BeFalse();
    }

    [Fact(DisplayName = "DI-195: an unresolvable sender address leaves Reply-To unset and is not flagged (the core refuses that send itself)")]
    public async Task SenderUnresolvable_NoReplyTo_NotFlagged()
    {
        var routing = await Resolve(Sut(Accounts([(Shared, SharedType)])), sender: null);

        routing.ReplyTo.Should().BeNull();
        routing.RepliesNotTracked.Should().BeFalse();
    }

    [Fact(DisplayName = "DI-195: a sender built without the account service (the old test seam) is unchanged")]
    public async Task NoAccountService_Unchanged()
    {
        var routing = await Resolve(Sut(null));

        routing.ReplyTo.Should().BeNull();
        routing.RepliesNotTracked.Should().BeFalse();
    }

    [Fact(DisplayName = "DI-195: the log lines carry ids and never an email address")]
    public async Task Logs_CarryIdsNeverAddresses()
    {
        var added = new CapturingLogger();
        var flagged = new CapturingLogger();

        await Resolve(Sut(Accounts([(Shared, SharedType)]), added));
        await Resolve(Sut(Accounts([]), flagged));

        added.Entries.Should().ContainSingle(e => e.Level == LogLevel.Information);
        flagged.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning);
        foreach (var entry in added.Entries.Concat(flagged.Entries))
        {
            entry.Text.Should().NotContain("@").And.NotContain("example.com");
            entry.Text.Should().Contain(ServiceRequest.ToString()).And.Contain(Matter.ToString());
        }
    }

    private sealed class CapturingLogger : ILogger<InquiryEmailSender>
    {
        public List<(LogLevel Level, string Text)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception)));
    }

    // ---------------------------------------------------------------------------------------------------------------------------------
    // The request body can never set it
    // ---------------------------------------------------------------------------------------------------------------------------------

    [Fact(DisplayName = "DI-195: a JSON request body carrying replyTo never sets ReplyTo")]
    public void RequestBody_CannotSetReplyTo()
    {
        const string body = """{"to":["a@example.com"],"subject":"s","body":"b","replyTo":["attacker@example.com"],"ReplyTo":["attacker@example.com"]}""";

        var request = JsonSerializer.Deserialize<SendCommunicationRequest>(body, new JsonSerializerOptions(JsonSerializerDefaults.Web));

        request.Should().NotBeNull();
        request!.To.Should().Equal("a@example.com");
        request.ReplyTo.Should().BeNull();
    }

    // ---------------------------------------------------------------------------------------------------------------------------------
    // The Graph message
    // ---------------------------------------------------------------------------------------------------------------------------------

    private static async Task<JsonElement> SentMessage(SendCommunicationRequest communication)
    {
        var transport = new Transport();
        var factory = new Mock<IGraphClientFactory>();
        factory.Setup(f => f.ForApp()).Returns(new GraphServiceClient(new HttpClient(transport)));
        var sender = new EmailChannelSender(factory.Object, NullLogger<EmailChannelSender>.Instance, InstantTimeProvider.Instance);

        await sender.SendAsync(new ChannelSendRequest
        {
            Communication = communication,
            FromAddress = "noreply@example.com",
            UserMode = false,
            CorrelationId = "di-195",
        });

        var body = transport.Bodies.Single(b => b.Path.EndsWith("/sendMail", StringComparison.OrdinalIgnoreCase)).Body!;
        return JsonDocument.Parse(body).RootElement.EnumerateObject().Single(p => p.NameEquals("Message") || p.NameEquals("message")).Value.Clone();
    }

    private static List<JsonProperty> ReplyToProperty(JsonElement message) =>
        message.EnumerateObject().Where(p => string.Equals(p.Name, "replyTo", StringComparison.OrdinalIgnoreCase)).ToList();

    [Fact(DisplayName = "DI-195: the email channel puts ReplyTo on the Graph message, in order")]
    public async Task EmailChannel_MapsReplyTo()
    {
        var message = await SentMessage(new SendCommunicationRequest
        {
            To = ["firm@example.com"],
            Subject = "Inquiry",
            Body = "b",
            ReplyTo = [Sender, Shared],
        });

        var property = ReplyToProperty(message).Should().ContainSingle().Subject.Value.EnumerateArray().ToList();
        property.Select(r => r.GetProperty("emailAddress").GetProperty("address").GetString()).Should().Equal(Sender, Shared);
    }

    public static IEnumerable<object?[]> NoUsableReplyTo() =>
    [
        [null],
        [Array.Empty<string>()],
        [new[] { " ", "" }],
    ];

    [Theory(DisplayName = "DI-195: with no ReplyTo (or only blank entries) the Graph message has no replyTo property at all")]
    [MemberData(nameof(NoUsableReplyTo))]
    public async Task EmailChannel_NoReplyTo_LeavesTheMessageShapeUnchanged(string[]? replyTo)
    {
        var message = await SentMessage(new SendCommunicationRequest
        {
            To = ["firm@example.com"],
            Subject = "Inquiry",
            Body = "b",
            ReplyTo = replyTo,
        });

        ReplyToProperty(message).Should().BeEmpty();
    }

    private sealed class Transport : HttpMessageHandler
    {
        public List<(string Path, string? Body)> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Bodies.Add((request.RequestUri!.AbsolutePath, request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken)));
            return request.RequestUri.AbsolutePath.EndsWith("/sendMail", StringComparison.OrdinalIgnoreCase)
                ? new HttpResponseMessage(HttpStatusCode.Accepted)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"value":[]}""", Encoding.UTF8, "application/json") };
        }
    }
}
