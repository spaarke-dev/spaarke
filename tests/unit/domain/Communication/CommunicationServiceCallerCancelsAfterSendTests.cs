using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Channels;
using Sprk.Bff.Api.Services.Communication.Models;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Communication;

/// <summary>
/// Ontology task 243, fix rounds 1 and 2 (F1, K1): the email has gone out once the channel sender returns, so its record, its
/// Internet-Message-Id stamp, the send-count increment, the thread, the enrichment and every other post-send step run whatever the
/// caller does next. The sender's Sent Items capture can now wait a few seconds,
/// long enough for a request abort or a caller's linked timeout to land; a record create on the caller's cancelled token throws
/// ("non-fatal", swallowed) and leaves a delivered email with no row.
/// The sender here is a double that cancels the caller's token and then returns success with an id, which is what the real sender
/// does when the caller cancels during its wait. The entity writer refuses a cancelled token, as the Dataverse client does.
/// MUTATION: passing the caller's token (not <see cref="CancellationToken.None"/>) to the record create, the id stamp, the
/// send-count increment, the thread resolve or the enrichment, on either path, fails the matching test below.
/// </summary>
public class CommunicationServiceCallerCancelsAfterSendTests
{
    private const string Mailbox = "noreply@contoso.com";
    private const string SentId = "<sent-id@example.test>";
    private const string UserOid = "20330000-0000-0000-0000-000000000001";
    private static readonly Guid EnabledSenderSystemUserId = Guid.Parse("20330000-0000-0000-0000-000000000002");

    private readonly Mock<IGenericEntityService> _entities = new();
    private readonly List<Entity> _created = new();
    private readonly List<(string Entity, Dictionary<string, object> Fields)> _updates = new();
    private readonly CancellationTokenSource _caller = new();
    private readonly Mock<ICommunicationDataverseService> _dataverse = new();
    private readonly Mock<ICommunicationEnrichmentService> _enrichment = new();
    private readonly Mock<IThreadResolver> _threads = new();
    private readonly List<Guid> _enriched = new();
    private readonly List<Guid> _threaded = new();
    private static readonly Guid AccountId = Guid.Parse("20330000-0000-0000-0000-000000000003");

    public CommunicationServiceCallerCancelsAfterSendTests()
    {
        _entities
            .Setup(s => s.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .Callback<Entity, CancellationToken>((entity, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                _created.Add(entity);
            })
            .ReturnsAsync(Guid.NewGuid());
        _entities
            .Setup(s => s.UpdateAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Callback<string, Guid, Dictionary<string, object>, CancellationToken>((entity, _, fields, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                _updates.Add((entity, fields));
            })
            .Returns(Task.CompletedTask);
        _entities
            .Setup(s => s.UpdateIfRowVersionMatchesAsync(
                It.IsAny<string>(), It.IsAny<Guid>(), "77", It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Callback<string, Guid, string, Dictionary<string, object>, CancellationToken>((entity, _, _, fields, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                _updates.Add((entity, fields));
            })
            .Returns(Task.CompletedTask);

        // The shared mailbox's send account: one send-enabled row, so the send-count increment runs (shared-mailbox path).
        var account = new Entity("sprk_communicationaccount", AccountId);
        account["sprk_emailaddress"] = Mailbox;
        account["sprk_sendenabled"] = true;
        account["sprk_isdefaultsender"] = true;
        _dataverse
            .Setup(c => c.QueryCommunicationAccountsAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([account]);
        _dataverse
            .Setup(c => c.QuerySystemUserByAzureAdOidAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(EnabledSenderSystemUserId);
        _entities
            .Setup(s => s.RetrieveAsync("sprk_communicationaccount", AccountId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns<string, Guid, string[], CancellationToken>((name, id, _, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                var row = new Entity(name, id) { RowVersion = "77" };
                row["sprk_sendstoday"] = 4;
                return Task.FromResult(row);
            });

        // Thread resolve and enrichment refuse a cancelled token, as their Dataverse and AI calls do; a call that gets through is recorded.
        _threads
            .Setup(t => t.ResolveAndAssignThreadAsync(It.IsAny<ThreadResolutionRequest>(), It.IsAny<CancellationToken>()))
            .Returns<ThreadResolutionRequest, CancellationToken>((r, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                _threaded.Add(r.CommunicationId);
                return Task.FromResult<Guid?>(null);
            });
        _enrichment
            // bff-performance-r1 task 010: the send calls the overload that carries the request's owner lookups.
            .Setup(e => e.EnrichAsync(It.IsAny<Guid>(), It.IsAny<CommunicationDirection>(), It.IsAny<NormalizedMessage>(), It.IsAny<Guid?>(),
                It.IsAny<Sprk.Bff.Api.Services.Dataverse.RecordOwnerLookupCache?>(), It.IsAny<CancellationToken>()))
            .Returns<Guid, CommunicationDirection, NormalizedMessage, Guid?, Sprk.Bff.Api.Services.Dataverse.RecordOwnerLookupCache?, CancellationToken>((id, _, _, _, _, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                _enriched.Add(id);
                return Task.CompletedTask;
            });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WhenTheCallerCancelsAfterASuccessfulSend_TheRecordIsStillCreated_AndTheIdStamped(bool userMode)
    {
        var sender = new Mock<ICommunicationChannelSender>();
        sender.SetupGet(s => s.SupportedType).Returns(CommunicationType.Email);
        sender
            .Setup(s => s.SendAsync(It.IsAny<ChannelSendRequest>(), It.IsAny<CancellationToken>()))
            .Returns<ChannelSendRequest, CancellationToken>((request, _) =>
            {
                _caller.Cancel(); // the caller gives up while the sender waits for Sent Items
                return Task.FromResult(new ChannelSendResult { FromAddress = request.FromAddress, ProviderMessageId = SentId });
            });

        var service = Sut(sender.Object);
        var request = Request(userMode);

        // The caller is gone, so what SendAsync returns or throws once its own token is cancelled is not the point: the email went out.
        try
        {
            await service.SendAsync(request, userMode ? UserContext() : null, _caller.Token);
        }
        catch (OperationCanceledException)
        {
            // a later, cancellable step may stop; the record and the stamp must already be written
        }

        sender.Verify(s => s.SendAsync(It.IsAny<ChannelSendRequest>(), It.IsAny<CancellationToken>()), Times.Once);
        _created.Should().ContainSingle(e => e.LogicalName == "sprk_communication", "a delivered email has its record, whatever the caller does");
        _updates.Should().Contain(u => u.Entity == "sprk_communication" && (string)u.Fields["sprk_internetmessageid"] == SentId,
            "the captured Internet-Message-Id is stamped on that record");
        // Fix round 2 (K1): the steps after the record run on the same uncancellable token, so the thread and the enrichment still happen.
        _threaded.Should().ContainSingle("the outbound thread is resolved after the send even though the caller cancelled");
        _enriched.Should().ContainSingle("the sent email is enriched after the send even though the caller cancelled");
    }

    /// <summary>
    /// Fix round 2 (K1): the shared mailbox's daily send count is incremented after the send, so a caller cancel during the
    /// capture's wait must not leave the count short (the daily limit would then never bite).
    /// </summary>
    [Fact]
    public async Task WhenTheCallerCancelsAfterASuccessfulSend_TheSharedMailboxSendCountIsStillIncremented()
    {
        var sender = CancellingSender();

        try
        {
            await Sut(sender.Object).SendAsync(Request(false), null, _caller.Token);
        }
        catch (OperationCanceledException)
        {
        }

        _updates.Should().Contain(
            u => u.Entity == "sprk_communicationaccount" && (int)u.Fields["sprk_sendstoday"] == 5,
            "the send count (4 before) is incremented to 5 on a token the caller cannot cancel");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WhenTheCallerDoesNotCancel_TheRecordIsCreated_AndTheIdStamped_AsBefore(bool userMode)
    {
        var sender = new Mock<ICommunicationChannelSender>();
        sender.SetupGet(s => s.SupportedType).Returns(CommunicationType.Email);
        sender
            .Setup(s => s.SendAsync(It.IsAny<ChannelSendRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ChannelSendRequest request, CancellationToken _) =>
                new ChannelSendResult { FromAddress = request.FromAddress, ProviderMessageId = SentId });

        await Sut(sender.Object).SendAsync(Request(userMode), userMode ? UserContext() : null, _caller.Token);

        _created.Should().ContainSingle(e => e.LogicalName == "sprk_communication");
        _updates.Should().Contain(u => u.Entity == "sprk_communication" && (string)u.Fields["sprk_internetmessageid"] == SentId);
    }

    private Mock<ICommunicationChannelSender> CancellingSender()
    {
        var sender = new Mock<ICommunicationChannelSender>();
        sender.SetupGet(s => s.SupportedType).Returns(CommunicationType.Email);
        sender
            .Setup(s => s.SendAsync(It.IsAny<ChannelSendRequest>(), It.IsAny<CancellationToken>()))
            .Returns<ChannelSendRequest, CancellationToken>((request, _) =>
            {
                _caller.Cancel();
                return Task.FromResult(new ChannelSendResult { FromAddress = request.FromAddress, ProviderMessageId = SentId });
            });
        return sender;
    }

    private CommunicationService Sut(ICommunicationChannelSender sender)
    {
        var options = new CommunicationOptions
        {
            ApprovedSenders = [new ApprovedSenderConfig { Email = Mailbox, DisplayName = "Contoso", IsDefault = true }],
            DefaultMailbox = Mailbox,
        };
        // The real account service over the doubles: one send-enabled account, and its count update goes through _entities.
        var accountService = new CommunicationAccountService(
            _dataverse.Object, _entities.Object, Mock.Of<IDistributedCache>(), NullLogger<CommunicationAccountService>.Instance);
        var senderValidator = new ApprovedSenderValidator(
            Microsoft.Extensions.Options.Options.Create(options),
            accountService,
            Mock.Of<IDistributedCache>(),
            NullLogger<ApprovedSenderValidator>.Instance);

        var dispatcher = new CommunicationChannelDispatcher(
            new[] { sender },
            new ICommunicationArchiver[] { new EmailArchiver(new EmlGenerationService(NullLogger<EmlGenerationService>.Instance)) });

        return new CommunicationService(
            dispatcher,
            senderValidator,
            _dataverse.Object,
            _entities.Object,
            Mock.Of<IDocumentDataverseService>(),
            accountService,
            null!, // JobSubmissionService: not reached
            _enrichment.Object,
            Microsoft.Extensions.Options.Options.Create(options),
            Sprk.Bff.Api.Tests.TestInfrastructure.CoreAncestorResolverFixtures.Inert(),
            new Sprk.Bff.Api.Tests.TestInfrastructure.RecordOwnershipResolverDouble(),
            NullLogger<CommunicationService>.Instance,
            _threads.Object);
    }

    private static SendCommunicationRequest Request(bool userMode) => new()
    {
        To = ["recipient@example.com"],
        Subject = "Budget inquiry",
        Body = "<p>Please explain.</p>",
        BodyFormat = BodyFormat.HTML,
        FromMailbox = userMode ? null : Mailbox,
        SendMode = userMode ? SendMode.User : SendMode.SharedMailbox,
        CommunicationType = CommunicationType.Email,
        CorrelationId = "task-243-cancel",
    };

    private static HttpContext UserContext()
    {
        var identity = new ClaimsIdentity(
            [new Claim("preferred_username", "user@contoso.com"), new Claim("oid", UserOid)], "test");
        return new DefaultHttpContext { User = new ClaimsPrincipal(identity) };
    }
}
