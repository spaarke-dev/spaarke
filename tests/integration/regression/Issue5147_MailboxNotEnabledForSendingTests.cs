// GitHub #5147: a mailbox that is not enabled for sending sends nothing. When its communication account says Send Enabled = No, a
// shared-mailbox email is refused before anything is sent or written. Driven through the real CommunicationService, ApprovedSenderValidator
// and CommunicationAccountService; the accounts are answered at the Dataverse boundary by the filter asked for. The status email of such a
// mailbox is covered in IntakeStatusNotifierTests.

using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Channels;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Jobs.Handlers;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

public sealed class Issue5147_MailboxNotEnabledForSendingTests
{
    private const string Mailbox = "legal@contoso.com";
    private const string OtherMailbox = "billing@contoso.com";

    private readonly List<Entity> _accounts = [];
    private readonly List<string> _sentFrom = [];
    private int _created;
    private Func<string, bool> _accountsUnreadable = _ => false;

    /// <summary>Named, or as the default sender of a request that names none; an account taken out of use afterwards still says No.</summary>
    [Theory]
    [InlineData(Mailbox, 0)]
    [InlineData("LEGAL@contoso.com", 0)]
    [InlineData(null, 0)]
    [InlineData(Mailbox, 1)]
    public async Task AMailboxSetToNo_SendsNothing_AndWritesNothing(string? from, int state)
    {
        Account(Mailbox, sendEnabled: false, state);

        var send = () => Service().SendAsync(Email(from));

        var refusal = (await send.Should().ThrowAsync<SdapProblemException>()).Which;
        (refusal.Code, refusal.StatusCode).Should().Be((CommunicationService.MailboxSendDisabledCode, 400));
        EbillingNotificationJobHandler.SendProvablyDidNotGoOut(refusal).Should().BeTrue("a job that sends must know that nothing went out");
        _sentFrom.Should().BeEmpty();
        _created.Should().Be(0);
    }

    [Theory]
    [InlineData("yes")]
    [InlineData("no value")]
    [InlineData("no account")]
    [InlineData("another mailbox is set to No")]
    [InlineData("a second account of the mailbox is set to Yes")]
    [InlineData("the accounts cannot be read")]
    [InlineData("the accounts set to Yes cannot be read")]
    public async Task EveryOtherMailbox_SendsAsBefore(string accounts)
    {
        switch (accounts)
        {
            case "yes": Account(Mailbox, sendEnabled: true); break;
            case "no value": Account(Mailbox, sendEnabled: null); break;
            case "another mailbox is set to No": Account(OtherMailbox, sendEnabled: false); break;
            case "a second account of the mailbox is set to Yes":
                Account(Mailbox, sendEnabled: false, state: 1);
                Account(Mailbox, sendEnabled: true);
                break;
            case "the accounts cannot be read":
                Account(Mailbox, sendEnabled: false);
                _accountsUnreadable = _ => true; // known limit: the send goes ahead, with a warning in the log
                break;
            case "the accounts set to Yes cannot be read":
                Account(Mailbox, sendEnabled: false, state: 1);
                Account(Mailbox, sendEnabled: true);
                _accountsUnreadable = filter => filter.Contains("sprk_sendenabled eq true", StringComparison.Ordinal);
                break;
        }

        await Service().SendAsync(Email(Mailbox));

        _sentFrom.Should().Equal(Mailbox);
        _created.Should().Be(1);
    }

    /// <summary>The setting is about the application sending from the mailbox, not about the person whose mailbox it is.</summary>
    [Fact]
    public async Task APersonsOwnSend_DoesNotAskTheSetting()
    {
        Account(Mailbox, sendEnabled: false);
        var caller = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim("oid", "51470000-0000-4000-8000-0000000000e1"), new Claim("preferred_username", Mailbox)], "test")),
        };

        await Service().SendAsync(Email(null) with { SendMode = SendMode.User }, caller);

        _sentFrom.Should().ContainSingle();
    }

    private static SendCommunicationRequest Email(string? from) => new()
    {
        To = ["counsel@other.example"],
        Subject = "Status",
        Body = "Done.",
        BodyFormat = BodyFormat.PlainText,
        CommunicationType = CommunicationType.Email,
        SendMode = SendMode.SharedMailbox,
        FromMailbox = from,
        CorrelationId = "corr-5147",
    };

    private void Account(string email, bool? sendEnabled, int state = 0)
    {
        var row = new Entity("sprk_communicationaccount", Guid.NewGuid())
        {
            ["sprk_emailaddress"] = email,
            ["sprk_name"] = email,
            ["statecode"] = new OptionSetValue(state),
        };
        if (sendEnabled is { } value)
            row["sprk_sendenabled"] = value;
        _accounts.Add(row);
    }

    /// <summary>Applies the "field eq value and …" filter as the real query does; a row without the value matches neither Yes nor No.</summary>
    private Entity[] Answer(string filter) => _accounts.Where(row => filter.Split(" and ").All(part =>
    {
        var tokens = part.Split(' ');
        tokens.Should().HaveCount(3);
        tokens[1].Should().Be("eq");
        var value = row.Contains(tokens[0]) ? row[tokens[0]] : null;
        return (value is OptionSetValue option ? option.Value : value)?.ToString()?.ToLowerInvariant() == tokens[2];
    })).ToArray();

    private CommunicationService Service()
    {
        var options = Options.Create(new CommunicationOptions
        {
            ApprovedSenders = [new ApprovedSenderConfig { Email = Mailbox, DisplayName = "Legal", IsDefault = true }],
            DefaultMailbox = Mailbox,
        });
        var dataverse = new Mock<IDataverseService>();
        dataverse.Setup(d => d.QueryCommunicationAccountsAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns((string filter, string _, CancellationToken _) => _accountsUnreadable(filter)
                ? Task.FromException<Entity[]>(new TimeoutException("Dataverse did not answer"))
                : Task.FromResult(Answer(filter)));
        var cache = new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions()));
        var accounts = new CommunicationAccountService(dataverse.Object, dataverse.Object, cache, NullLogger<CommunicationAccountService>.Instance);

        var communications = new Mock<ICommunicationDataverseService>();
        communications.Setup(c => c.QuerySystemUserByAzureAdOidAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Guid.Parse("51470000-0000-4000-8000-0000000000e2"));
        var entities = new Mock<IGenericEntityService>();
        entities.Setup(e => e.CreateAsync(It.Is<Entity>(c => c.LogicalName == "sprk_communication"), It.IsAny<CancellationToken>()))
            .Callback(() => _created++)
            .ReturnsAsync(Guid.NewGuid());

        return new CommunicationService(
            new CommunicationChannelDispatcher([new Sender(_sentFrom)], []),
            new ApprovedSenderValidator(options, accounts, cache, NullLogger<ApprovedSenderValidator>.Instance),
            communications.Object, entities.Object, Mock.Of<IDocumentDataverseService>(), accounts,
            jobSubmissionService: null!, Mock.Of<ICommunicationEnrichmentService>(), options,
            CoreAncestorResolverFixtures.Inert(), new RecordOwnershipResolverDouble(), NullLogger<CommunicationService>.Instance);
    }

    private sealed class Sender(List<string> sentFrom) : ICommunicationChannelSender
    {
        public CommunicationType SupportedType => CommunicationType.Email;

        public Task<ChannelSendResult> SendAsync(ChannelSendRequest request, CancellationToken cancellationToken = default)
        {
            sentFrom.Add(request.FromAddress);
            return Task.FromResult(new ChannelSendResult { FromAddress = request.FromAddress });
        }
    }
}
