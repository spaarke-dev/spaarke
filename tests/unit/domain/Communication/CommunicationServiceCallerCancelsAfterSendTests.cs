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
/// Ontology task 243, fix round 1 (F1): the email has gone out once the channel sender returns, so its record and its
/// Internet-Message-Id stamp are written whatever the caller does next. The sender's Sent Items capture can now wait a few seconds,
/// long enough for a request abort or a caller's linked timeout to land; a record create on the caller's cancelled token throws
/// ("non-fatal", swallowed) and leaves a delivered email with no row.
/// The sender here is a double that cancels the caller's token and then returns success with an id, which is what the real sender
/// does when the caller cancels during its wait. The entity writer refuses a cancelled token, as the Dataverse client does.
/// MUTATION: passing the caller's token (not <see cref="CancellationToken.None"/>) to the record create or the id stamp, on either
/// path, fails the matching test below.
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

    private CommunicationService Sut(ICommunicationChannelSender sender)
    {
        var options = new CommunicationOptions
        {
            ApprovedSenders = [new ApprovedSenderConfig { Email = Mailbox, DisplayName = "Contoso", IsDefault = true }],
            DefaultMailbox = Mailbox,
        };
        var senderValidator = new ApprovedSenderValidator(
            Microsoft.Extensions.Options.Options.Create(options),
            new CommunicationAccountService(
                Mock.Of<IDataverseService>(), Mock.Of<IDataverseService>(), Mock.Of<IDistributedCache>(),
                NullLogger<CommunicationAccountService>.Instance),
            Mock.Of<IDistributedCache>(),
            NullLogger<ApprovedSenderValidator>.Instance);
        var communicationDataverse = new Mock<ICommunicationDataverseService>();
        communicationDataverse
            .Setup(c => c.QuerySystemUserByAzureAdOidAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(EnabledSenderSystemUserId);

        var dispatcher = new CommunicationChannelDispatcher(
            new[] { sender },
            new ICommunicationArchiver[] { new EmailArchiver(new EmlGenerationService(NullLogger<EmlGenerationService>.Instance)) });

        return new CommunicationService(
            dispatcher,
            senderValidator,
            communicationDataverse.Object,
            _entities.Object,
            Mock.Of<IDocumentDataverseService>(),
            null!, // CommunicationAccountService: not reached without a send-count account or attachments
            null!, // JobSubmissionService: not reached
            Mock.Of<ICommunicationEnrichmentService>(),
            Microsoft.Extensions.Options.Options.Create(options),
            Sprk.Bff.Api.Tests.TestInfrastructure.CoreAncestorResolverFixtures.Inert(),
            new Sprk.Bff.Api.Tests.TestInfrastructure.RecordOwnershipResolverDouble(),
            NullLogger<CommunicationService>.Instance);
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
