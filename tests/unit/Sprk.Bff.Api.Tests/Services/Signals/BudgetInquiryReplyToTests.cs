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
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Channels;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Signals.Actions;
using Sprk.Bff.Api.Tests.Services.Communication;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Signals;

/// <summary>
/// DI-195 (#3617): a budget inquiry is sent as the signed-in user, so the firm's reply lands in that user's mailbox. Inbound capture reads only
/// the receive-enabled communication accounts, so a sender who is not one of them never gets the reply filed. The inquiry's send adds the ONE
/// intake mailbox (receive-enabled, the default sender, really a Shared account, monitoring the Inbox) to Reply-To, or flags the send when there
/// is none or several (never a guess), or flags that the check could not be run. It never blocks the send.
/// </summary>
public class BudgetInquiryReplyToTests
{
    private const string Intake = "intake@example.com";
    private const string Mailbox = "real.sender@example.com";
    private const string SignInName = "sender.signin@example.com";
    private static readonly Guid Matter = Guid.Parse("00000000-0000-4000-8000-0000000000a1");
    private static readonly Guid ServiceRequest = Guid.Parse("00000000-0000-4000-8000-0000000000a2");
    private static readonly Guid CallerOid = Guid.Parse("00000000-0000-4000-8000-0000000000b1");

    private const int SharedType = 100000000;
    private const int ServiceType = 100000001;
    private const int UserType = 100000002;

    // ---------------------------------------------------------------------------------------------------------------------------------
    // Doubles
    // ---------------------------------------------------------------------------------------------------------------------------------

    /// <summary>One communication account row as Dataverse holds it. <paramref name="Type"/> null means the column was not returned.</summary>
    public sealed record Acct(
        string Address, int? Type = SharedType, bool Receive = true, bool Send = true, bool Default = true, string? Folder = null)
    {
        public Guid Id { get; } = Guid.NewGuid();
    }

    private static CommunicationAccountService Accounts(IEnumerable<Acct> rows, Exception? receiveFault = null, Exception? sendFault = null)
    {
        var all = rows.ToList();
        var dataverse = new Mock<ICommunicationDataverseService>();
        dataverse
            .Setup(d => d.QueryCommunicationAccountsAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns((string filter, string _, CancellationToken _) =>
            {
                var receive = filter.Contains("sprk_receiveenabled eq true", StringComparison.Ordinal);
                if ((receive ? receiveFault : sendFault) is { } fault)
                    return Task.FromException<Entity[]>(fault);

                return Task.FromResult(all.Where(a => receive ? a.Receive : a.Send).Select(a =>
                {
                    var row = new Entity("sprk_communicationaccount", a.Id)
                    {
                        ["sprk_emailaddress"] = a.Address,
                        ["sprk_name"] = a.Address,
                        ["sprk_isdefaultsender"] = a.Default,
                    };
                    if (a.Type is { } type) row["sprk_accounttype"] = new OptionSetValue(type);
                    if (a.Folder is not null) row["sprk_monitorfolder"] = a.Folder;
                    return row;
                }).ToArray());
            });
        return new CommunicationAccountService(
            dataverse.Object, Mock.Of<IGenericEntityService>(), Mock.Of<Microsoft.Extensions.Caching.Distributed.IDistributedCache>(),
            NullLogger<CommunicationAccountService>.Instance);
    }

    private static ClaimsPrincipal Caller(string? signIn = SignInName, string? email = null, Guid? oid = null)
    {
        var claims = new List<Claim>();
        if (signIn is not null) claims.Add(new Claim("preferred_username", signIn));
        if (email is not null) claims.Add(new Claim("email", email));
        claims.Add(new Claim("oid", (oid ?? CallerOid).ToString()));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, "test"));
    }

    /// <summary>The caller's own Dataverse client: answers the systemuser read with <paramref name="mailbox"/> (one row), no row, or a failure.</summary>
    public sealed class OwnMailbox
    {
        public List<string> Gets { get; } = [];
        public Mock<IDataverseUserClient> Client { get; } = new();

        public OwnMailbox(string? mailbox = Mailbox, int rows = 1, bool fail = false, Exception? @throw = null, bool hang = false)
        {
            Client.Setup(u => u.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Returns(async (string path, CancellationToken ct) =>
                {
                    Gets.Add(path);
                    if (hang)
                        await Task.Delay(Timeout.Infinite, ct);
                    if (@throw is not null)
                        throw @throw;
                    if (fail)
                        return DataverseUserResponse.Fail(403, "forbidden", "no");
                    var items = Enumerable.Range(0, rows)
                        .Select(_ => mailbox is null ? "{}" : $"{{\"internalemailaddress\":\"{mailbox}\"}}");
                    return DataverseUserResponse.Ok(200, JsonDocument.Parse($"{{\"value\":[{string.Join(",", items)}]}}").RootElement.Clone());
                });
        }
    }

    private static InquiryEmailSender Sut(
        CommunicationAccountService? accounts, OwnMailbox? own, ILogger<InquiryEmailSender>? logger = null, IHttpContextAccessor? http = null,
        CommunicationService? communication = null) =>
        new(communication!, http ?? new HttpContextAccessor(), null, accounts, logger, own?.Client.Object);

    private static Task<InquiryReplyRouting> Resolve(InquiryEmailSender sut, ClaimsPrincipal? caller = null, TimeSpan? timeout = null, CancellationToken ct = default) =>
        sut.ResolveReplyRoutingAsync(caller ?? Caller(), Matter, ServiceRequest, ct, timeout);

    private static readonly Acct GoodIntake = new(Intake);

    private static void AssertUnchanged(InquiryReplyRouting routing)
    {
        routing.ReplyTo.Should().BeNull();
        routing.RepliesNotTracked.Should().BeFalse();
        routing.NotChecked.Should().BeFalse();
    }

    // ---------------------------------------------------------------------------------------------------------------------------------
    // Collected: nothing changes
    // ---------------------------------------------------------------------------------------------------------------------------------

    [Fact(DisplayName = "DI-195: the sign-in name is a receive-enabled mailbox: nothing changes, and the caller's mailbox is not even read")]
    public async Task SignInNameCollected_Unchanged_NoSystemUserRead()
    {
        var own = new OwnMailbox();

        AssertUnchanged(await Resolve(Sut(Accounts([new Acct(SignInName, UserType), GoodIntake]), own)));

        own.Gets.Should().BeEmpty();
    }

    [Fact(DisplayName = "DI-195: the email claim is a receive-enabled mailbox: nothing changes")]
    public async Task EmailClaimCollected_Unchanged()
    {
        var own = new OwnMailbox();

        AssertUnchanged(await Resolve(Sut(Accounts([new Acct("claim.email@example.com", UserType), GoodIntake]), own), Caller(email: "claim.email@example.com")));

        own.Gets.Should().BeEmpty();
    }

    [Fact(DisplayName = "DI-195: the caller's real mailbox (internalemailaddress) is receive-enabled though the claims are not: nothing changes")]
    public async Task OwnMailboxCollected_Unchanged()
    {
        AssertUnchanged(await Resolve(Sut(Accounts([new Acct(Mailbox, UserType), GoodIntake]), new OwnMailbox())));
    }

    [Fact(DisplayName = "DI-195: the sender's receive-enabled account monitors another folder: not collected, so Reply-To adds the intake")]
    public async Task SenderMonitorsAnotherFolder_NotCollected_ReplyToIntake()
    {
        var routing = await Resolve(Sut(Accounts([new Acct(SignInName, UserType, Folder: "Archive"), new Acct(Mailbox, UserType, Folder: "Archive"), GoodIntake]), new OwnMailbox()));

        routing.ReplyTo.Should().Equal(Mailbox, Intake);
        routing.RepliesNotTracked.Should().BeFalse();
        routing.NotChecked.Should().BeFalse();
    }

    [Fact(DisplayName = "DI-195: addresses compare by the mailbox key: another case and a +tag are the same mailbox")]
    public async Task CollectedComparison_UsesTheMailboxKey()
    {
        AssertUnchanged(await Resolve(Sut(Accounts([new Acct("Real.Sender@Example.com", UserType), GoodIntake]), new OwnMailbox(mailbox: "real.sender+inquiry@example.com"))));
    }

    [Fact(DisplayName = "DI-195: the caller equal to the only intake mailbox in another case is collected")]
    public async Task CallerIsTheIntake_DifferentCase_IsCollected()
    {
        AssertUnchanged(await Resolve(Sut(Accounts([new Acct("INTAKE@Example.com")]), new OwnMailbox()), Caller(signIn: "intake@example.com")));
    }

    // ---------------------------------------------------------------------------------------------------------------------------------
    // Not collected: the one intake
    // ---------------------------------------------------------------------------------------------------------------------------------

    [Fact(DisplayName = "DI-195: not collected and exactly one intake: Reply-To is the caller's real mailbox (never the sign-in name), then the intake")]
    public async Task OneIntake_ReplyToIsOwnMailboxThenIntake()
    {
        var own = new OwnMailbox();

        var routing = await Resolve(Sut(Accounts([GoodIntake]), own));

        routing.ReplyTo.Should().Equal(Mailbox, Intake);
        routing.RepliesNotTracked.Should().BeFalse();
        routing.NotChecked.Should().BeFalse();
        own.Gets.Should().ContainSingle().Which.Should().Contain("systemusers?").And.Contain("internalemailaddress").And.Contain(CallerOid.ToString("D")).And.Contain("isdisabled eq false");
    }

    [Theory(DisplayName = "DI-195: a Shared default-sender account monitoring the Inbox qualifies (no folder, Inbox, any case)")]
    [InlineData(null)]
    [InlineData("Inbox")]
    [InlineData("inbox")]
    public async Task InboxFolders_Qualify(string? folder)
    {
        var routing = await Resolve(Sut(Accounts([new Acct(Intake, Folder: folder)]), new OwnMailbox()));

        routing.ReplyTo.Should().Equal(Mailbox, Intake);
    }

    public static IEnumerable<object[]> NotAnIntake() =>
    [
        ["not the default sender", new Acct(Intake, Default: false)],
        ["a User account", new Acct(Intake, UserType)],
        ["a Service account", new Acct(Intake, ServiceType)],
        ["its type was not returned (defaulted to Shared)", new Acct(Intake, Type: null)],
        ["a folder other than the Inbox", new Acct(Intake, Folder: "Archive")],
        ["a blank folder name", new Acct(Intake, Folder: " ")],
        ["not send-enabled (so not the default sender)", new Acct(Intake, Send: false)],
        ["not receive-enabled", new Acct(Intake, Receive: false)],
        ["a blank address", new Acct(" ")],
    ];

    [Theory(DisplayName = "DI-195: an account that is not the default sender, not really Shared, not on the Inbox or not receiving is never the intake: flagged, no Reply-To")]
    [MemberData(nameof(NotAnIntake))]
    public async Task NotAnIntake_FlaggedNoReplyTo(string why, Acct account)
    {
        var routing = await Resolve(Sut(Accounts([account]), new OwnMailbox()));

        routing.ReplyTo.Should().BeNull(why);
        routing.RepliesNotTracked.Should().BeTrue(why);
        routing.NotChecked.Should().BeFalse(why);
    }

    [Fact(DisplayName = "DI-195: no receive-enabled account at all: flagged")]
    public async Task NoReceiveAccounts_Flagged()
    {
        var routing = await Resolve(Sut(Accounts([]), new OwnMailbox()));

        routing.ReplyTo.Should().BeNull();
        routing.RepliesNotTracked.Should().BeTrue();
    }

    [Fact(DisplayName = "DI-195: two accounts qualify: no guess, no Reply-To, flagged")]
    public async Task TwoIntakes_NoGuess_Flagged()
    {
        var routing = await Resolve(Sut(Accounts([new Acct("a-intake@example.com"), new Acct("b-intake@example.com")]), new OwnMailbox()));

        routing.ReplyTo.Should().BeNull();
        routing.RepliesNotTracked.Should().BeTrue();
        routing.NotChecked.Should().BeFalse();
    }

    [Fact(DisplayName = "DI-195: one qualifying intake among accounts that do not qualify is the one")]
    public async Task OneQualifies_AmongOthers()
    {
        var routing = await Resolve(Sut(Accounts([new Acct("a-user@example.com", UserType), new Acct("b-shared@example.com", Default: false), GoodIntake]), new OwnMailbox()));

        routing.ReplyTo.Should().Equal(Mailbox, Intake);
    }

    // ---------------------------------------------------------------------------------------------------------------------------------
    // Faults: the send proceeds, flagged "not checked"
    // ---------------------------------------------------------------------------------------------------------------------------------

    [Fact(DisplayName = "DI-195: the receive-enabled accounts cannot be read: not checked, no Reply-To, not flagged as untracked, a warning is logged")]
    public async Task ReceiveAccountsFault_NotChecked()
    {
        var logger = new CapturingLogger();

        var routing = await Resolve(Sut(Accounts([], receiveFault: new InvalidOperationException("dataverse down")), new OwnMailbox(), logger));

        routing.ReplyTo.Should().BeNull();
        routing.RepliesNotTracked.Should().BeFalse();
        routing.NotChecked.Should().BeTrue();
        logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning);
    }

    [Fact(DisplayName = "DI-195: the send-enabled accounts cannot be read: not checked (never 'no intake')")]
    public async Task SendAccountsFault_NotChecked()
    {
        var routing = await Resolve(Sut(Accounts([GoodIntake], sendFault: new InvalidOperationException("dataverse down")), new OwnMailbox()));

        routing.ReplyTo.Should().BeNull();
        routing.RepliesNotTracked.Should().BeFalse();
        routing.NotChecked.Should().BeTrue();
    }

    public static IEnumerable<object[]> OwnMailboxUnreadable() =>
    [
        ["the read is refused", new OwnMailbox(fail: true)],
        ["no row", new OwnMailbox(rows: 0)],
        ["several rows", new OwnMailbox(rows: 2)],
        ["a blank address", new OwnMailbox(mailbox: " ")],
        ["no address column", new OwnMailbox(mailbox: null)],
        ["the client throws", new OwnMailbox(@throw: new HttpRequestException("down"))],
    ];

    [Theory(DisplayName = "DI-195: the caller's own mailbox address cannot be read: not checked, no Reply-To (the sign-in name is never used)")]
    [MemberData(nameof(OwnMailboxUnreadable))]
    public async Task OwnMailboxUnreadable_NotChecked(string why, OwnMailbox own)
    {
        var routing = await Resolve(Sut(Accounts([GoodIntake]), own));

        routing.ReplyTo.Should().BeNull(why);
        routing.RepliesNotTracked.Should().BeFalse(why);
        routing.NotChecked.Should().BeTrue(why);
    }

    [Fact(DisplayName = "DI-195: a caller with no object id cannot have their mailbox read: not checked")]
    public async Task NoObjectId_NotChecked()
    {
        var caller = new ClaimsPrincipal(new ClaimsIdentity([new Claim("preferred_username", SignInName)], "test"));
        var own = new OwnMailbox();

        var routing = await Resolve(Sut(Accounts([GoodIntake]), own), caller);

        routing.NotChecked.Should().BeTrue();
        own.Gets.Should().BeEmpty();
    }

    [Fact(DisplayName = "DI-195: a read that outlasts the timeout is a fault of the check (not checked), not a cancellation")]
    public async Task ReadTimesOut_NotChecked_NotACancellation()
    {
        using var caller = new CancellationTokenSource();

        var routing = await Resolve(Sut(Accounts([GoodIntake]), new OwnMailbox(hang: true)), timeout: TimeSpan.FromMilliseconds(100), ct: caller.Token);

        routing.NotChecked.Should().BeTrue();
        routing.ReplyTo.Should().BeNull();
        caller.IsCancellationRequested.Should().BeFalse();
    }

    [Fact(DisplayName = "DI-195: the routing reads are bounded by a 5 second timeout")]
    public void RoutingTimeout_IsFiveSeconds() => InquiryEmailSender.RoutingReadTimeout.Should().Be(TimeSpan.FromSeconds(5));

    [Fact(DisplayName = "DI-195: the caller's own cancellation is not swallowed")]
    public async Task CallerCancellation_Propagates()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var act = () => Resolve(Sut(Accounts([GoodIntake]), new OwnMailbox()), ct: cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    // ---------------------------------------------------------------------------------------------------------------------------------
    // Does not apply
    // ---------------------------------------------------------------------------------------------------------------------------------

    [Fact(DisplayName = "DI-195: a sender built without the account service or the caller's client (the old test seam) is unchanged")]
    public async Task NoServices_Unchanged()
    {
        AssertUnchanged(await Resolve(Sut(null, new OwnMailbox())));
        AssertUnchanged(await Resolve(Sut(Accounts([GoodIntake]), null)));
    }

    [Fact(DisplayName = "DI-195: a caller with no address claim at all is left to the core (it refuses the send): unchanged, nothing read")]
    public async Task NoAddressClaim_Unchanged_NothingRead()
    {
        var own = new OwnMailbox();
        var caller = new ClaimsPrincipal(new ClaimsIdentity([new Claim("oid", CallerOid.ToString())], "test"));

        AssertUnchanged(await Resolve(Sut(Accounts([GoodIntake]), own), caller));

        own.Gets.Should().BeEmpty();
    }

    [Fact(DisplayName = "DI-195: the log lines carry ids and never an email address")]
    public async Task Logs_CarryIdsNeverAddresses()
    {
        var added = new CapturingLogger();
        var flagged = new CapturingLogger();
        var unchecked_ = new CapturingLogger();

        await Resolve(Sut(Accounts([GoodIntake]), new OwnMailbox(), added));
        await Resolve(Sut(Accounts([]), new OwnMailbox(), flagged));
        await Resolve(Sut(Accounts([GoodIntake]), new OwnMailbox(mailbox: null), unchecked_));

        added.Entries.Should().ContainSingle(e => e.Level == LogLevel.Information);
        flagged.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning);
        unchecked_.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning);
        foreach (var entry in added.Entries.Concat(flagged.Entries).Concat(unchecked_.Entries))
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
    // The wiring: the request handed to the core, the result handed back, the executor's result, the commit warnings
    // ---------------------------------------------------------------------------------------------------------------------------------

    private static BudgetInquiryRequest Inquiry(Guid? matter = null) =>
        new(matter ?? Matter, ["firm@example.com"], "Budget inquiry", "Please explain the overage.", true);

    [Fact(DisplayName = "DI-195: the request handed to the core carries the Reply-To the routing chose, and the routing rides with it")]
    public async Task PrepareAndRoute_RequestCarriesTheReplyTo()
    {
        var sut = Sut(Accounts([GoodIntake]), new OwnMailbox());

        var prepared = await sut.PrepareAndRouteAsync(Inquiry(), ServiceRequest, Caller(), CancellationToken.None);

        prepared.Send.ReplyTo.Should().Equal(Mailbox, Intake);
        prepared.Routing.ReplyTo.Should().Equal(Mailbox, Intake);
        prepared.Send.To.Should().Equal("firm@example.com");
        prepared.Send.Associations![0].EntityId.Should().Be(ServiceRequest);
    }

    [Fact(DisplayName = "DI-195: with no Reply-To chosen the request handed to the core has none, and the flags ride with it")]
    public async Task PrepareAndRoute_NoReplyTo_FlagsRideAlong()
    {
        var none = await Sut(Accounts([]), new OwnMailbox()).PrepareAndRouteAsync(Inquiry(), ServiceRequest, Caller(), CancellationToken.None);
        var broken = await Sut(Accounts([], receiveFault: new InvalidOperationException("down")), new OwnMailbox()).PrepareAndRouteAsync(Inquiry(), ServiceRequest, Caller(), CancellationToken.None);

        none.Send.ReplyTo.Should().BeNull();
        none.Routing.RepliesNotTracked.Should().BeTrue();
        broken.Send.ReplyTo.Should().BeNull();
        broken.Routing.NotChecked.Should().BeTrue();
    }

    [Fact(DisplayName = "DI-195: the sender's result carries the routing's flags")]
    public void ResultOf_CarriesTheFlags()
    {
        var response = new SendCommunicationResponse
        {
            GraphMessageId = "m",
            CommunicationId = Guid.NewGuid(),
            Status = default,
            SentAt = DateTimeOffset.UtcNow,
            From = "a@example.com",
            ArchivalWarning = "w",
        };

        var untracked = InquiryEmailSender.ResultOf(response, new InquiryReplyRouting(null, true));
        var unchecked_ = InquiryEmailSender.ResultOf(response, new InquiryReplyRouting(null, false, NotChecked: true));
        var plain = InquiryEmailSender.ResultOf(response, InquiryReplyRouting.Unchanged);

        untracked.RepliesNotTracked.Should().BeTrue();
        untracked.ReplyRoutingNotChecked.Should().BeFalse();
        unchecked_.ReplyRoutingNotChecked.Should().BeTrue();
        unchecked_.RepliesNotTracked.Should().BeFalse();
        plain.RepliesNotTracked.Should().BeFalse();
        plain.ReplyRoutingNotChecked.Should().BeFalse();
        plain.CommunicationId.Should().Be(response.CommunicationId);
        plain.ArchivalWarning.Should().Be("w");
    }

    private static HttpContext SignedIn() => new DefaultHttpContext { User = Caller() };

    private static async Task<(InquirySendResult Result, List<ChannelSendRequest> Sent)> FullSend(CommunicationAccountService accounts, OwnMailbox own)
    {
        var harness = new BudgetInquiryEmailFilingTests.SendHarness(jobs: CommunicationPostSendTests.BuildJobQueue([], postSendSubmit: null));
        var sut = Sut(accounts, own, http: new HttpContextAccessor { HttpContext = SignedIn() }, communication: harness.Service);

        var result = await sut.SendAsync(Inquiry(BudgetInquiryEmailFilingTests.MatterId), BudgetInquiryEmailFilingTests.ServiceRequestId, CancellationToken.None);
        return (result, harness.Sent);
    }

    [Fact(DisplayName = "DI-195: through the real send, the message the channel is handed carries Reply-To = caller's mailbox then the intake")]
    public async Task FullSend_ChannelRequestCarriesTheReplyTo()
    {
        var (result, sent) = await FullSend(Accounts([GoodIntake]), new OwnMailbox());

        sent.Should().ContainSingle().Which.Communication.ReplyTo.Should().Equal(Mailbox, Intake);
        result.RepliesNotTracked.Should().BeFalse();
        result.ReplyRoutingNotChecked.Should().BeFalse();
    }

    [Fact(DisplayName = "DI-195: through the real send, no intake means no Reply-To on the message and RepliesNotTracked on the result")]
    public async Task FullSend_NoIntake_FlagReturned()
    {
        var (result, sent) = await FullSend(Accounts([]), new OwnMailbox());

        sent.Should().ContainSingle().Which.Communication.ReplyTo.Should().BeNull();
        result.RepliesNotTracked.Should().BeTrue();
        result.ReplyRoutingNotChecked.Should().BeFalse();
    }

    [Fact(DisplayName = "DI-195: through the real send, a failing check still sends (no Reply-To) and the result says it was not checked")]
    public async Task FullSend_CheckFaults_StillSends_NotCheckedReturned()
    {
        var (result, sent) = await FullSend(Accounts([], receiveFault: new InvalidOperationException("down")), new OwnMailbox());

        sent.Should().ContainSingle().Which.Communication.ReplyTo.Should().BeNull();
        result.ReplyRoutingNotChecked.Should().BeTrue();
        result.RepliesNotTracked.Should().BeFalse();
    }

    [Fact(DisplayName = "DI-195: through the real send, a collected sender sends exactly as before")]
    public async Task FullSend_Collected_Unchanged()
    {
        var (result, sent) = await FullSend(Accounts([new Acct(SignInName, UserType), GoodIntake]), new OwnMailbox());

        sent.Should().ContainSingle().Which.Communication.ReplyTo.Should().BeNull();
        result.RepliesNotTracked.Should().BeFalse();
        result.ReplyRoutingNotChecked.Should().BeFalse();
    }

    private sealed class StubSender(InquirySendResult result) : InquiryEmailSender(null!, null!)
    {
        public override Task<InquirySendResult> SendAsync(BudgetInquiryRequest request, Guid serviceRequestId, CancellationToken ct) =>
            Task.FromResult(result);
    }

    private static BudgetInquiryExecutor Executor(InquirySendResult sends) =>
        new(Mock.Of<IDataverseUserClient>(), Mock.Of<IRecordOwnershipResolver>(), new StubSender(sends), new HttpContextAccessor(),
            NullLogger<BudgetInquiryExecutor>.Instance);

    [Fact(DisplayName = "DI-195: the executor's Sent result carries RepliesNotTracked, and the commit warning is the fixed code")]
    public async Task SendOnly_CarriesRepliesNotTracked_ToTheWarning()
    {
        var result = await Executor(new InquirySendResult(Guid.NewGuid(), RepliesNotTracked: true)).SendOnlyAsync(Inquiry(), ServiceRequest, default);

        result.Outcome.Should().Be(BudgetInquiryOutcome.Sent);
        result.RepliesNotTracked.Should().BeTrue();
        result.ReplyRoutingNotChecked.Should().BeFalse();
        var outcome = BudgetInquiryActionExecutor.ToOutcome(result);
        outcome.Warning.Should().Be("inquiry_replies_not_tracked");
        outcome.AlsoWarnings.Should().BeNull();
    }

    [Fact(DisplayName = "DI-195: the executor's Sent result carries ReplyRoutingNotChecked, and the commit warning is the fixed code")]
    public async Task SendOnly_CarriesNotChecked_ToTheWarning()
    {
        var result = await Executor(new InquirySendResult(Guid.NewGuid(), ReplyRoutingNotChecked: true)).SendOnlyAsync(Inquiry(), ServiceRequest, default);

        result.Outcome.Should().Be(BudgetInquiryOutcome.Sent);
        result.ReplyRoutingNotChecked.Should().BeTrue();
        result.RepliesNotTracked.Should().BeFalse();
        BudgetInquiryActionExecutor.ToOutcome(result).Warning.Should().Be("inquiry_reply_routing_not_checked");
    }

    [Fact(DisplayName = "DI-195: a failed archive and untracked replies BOTH reach the outcome, the archival warning first")]
    public async Task SendOnly_ArchivalAndRepliesWarnings_BothSurvive()
    {
        var result = await Executor(new InquirySendResult(Guid.NewGuid(), "archival failed", RepliesNotTracked: true)).SendOnlyAsync(Inquiry(), ServiceRequest, default);

        var outcome = BudgetInquiryActionExecutor.ToOutcome(result);

        outcome.Warning.Should().Be("inquiry_email_not_archived");
        outcome.AlsoWarnings.Should().Equal("inquiry_replies_not_tracked");
    }

    [Fact(DisplayName = "DI-195: a plain Sent result carries no flag and no warning")]
    public async Task SendOnly_Plain_NoFlags()
    {
        var result = await Executor(new InquirySendResult(Guid.NewGuid())).SendOnlyAsync(Inquiry(), ServiceRequest, default);

        result.RepliesNotTracked.Should().BeFalse();
        result.ReplyRoutingNotChecked.Should().BeFalse();
        var outcome = BudgetInquiryActionExecutor.ToOutcome(result);
        outcome.Warning.Should().BeNull();
        outcome.AlsoWarnings.Should().BeNull();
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
            ReplyTo = [Mailbox, Intake],
        });

        var property = ReplyToProperty(message).Should().ContainSingle().Subject.Value.EnumerateArray().ToList();
        property.Select(r => r.GetProperty("emailAddress").GetProperty("address").GetString()).Should().Equal(Mailbox, Intake);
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
