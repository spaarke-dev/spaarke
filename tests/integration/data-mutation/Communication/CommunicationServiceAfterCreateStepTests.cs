using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Channels;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping;
using Sprk.Bff.Api.Tests.Services.Communication;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Communication;

/// <summary>
/// #4948: the communication a send records runs the same after-create step, once, after its create: the stamp ends on the root of the record it is
/// filed under as that is after the create, and the step's outcome never changes the send's answer. KEEP path: tests/integration/data-mutation (ADR-038).
/// </summary>
public sealed class CommunicationServiceAfterCreateStepTests
{
    private static readonly Guid Invoice = Guid.Parse("49480000-0000-4000-8000-000000000011");
    private static readonly Guid Matter = Guid.Parse("49480000-0000-4000-8000-0000000000a1");
    private static readonly Guid NewMatter = Guid.Parse("49480000-0000-4000-8000-0000000000a2");
    private static readonly Guid Row = Guid.Parse("49480000-0000-4000-8000-0000000000c2");
    private const string SenderOid = "49480000-0000-4000-8000-0000000000e1";

    private readonly StampWorld _world = new();
    private readonly CapturingLogger<CommunicationService> _log = new();
    private int _creates;
    private int _sends;

    [Theory]
    [InlineData(CommunicationType.Message)]
    [InlineData(CommunicationType.Email)]
    public async Task ARecordRefiledDuringTheCreate_TheStampEndsOnItsNewRoot_AndNothingElseIsWritten(CommunicationType type)
    {
        _world.Row("sprk_invoice", Invoice, [("sprk_matter", "sprk_matter", NewMatter)]);

        var response = await Service(_world.AfterWriteRestamp).SendAsync(FiledUnderTheInvoice(type), Caller(), CancellationToken.None);

        response.CommunicationId.Should().Be(Row);
        var created = _world.Created.Single();
        created.GetAttributeValue<EntityReference>("sprk_regardingmatter").Id.Should().Be(Matter, "the stamp as derived before the create");
        var stored = _world.RowOf("sprk_communication", Row);
        stored.GetAttributeValue<EntityReference>("sprk_regardingmatter").Id.Should().Be(NewMatter);
        AfterCreateSteps.BesidesTheStamp(stored).Should().BeEquivalentTo(AfterCreateSteps.BesidesTheStamp(created));
        _world.Patches.Should().ContainSingle("the step runs once per created row");
    }

    [Theory]
    [InlineData(CommunicationType.Message, AfterCreateSteps.Throws)]
    [InlineData(CommunicationType.Message, AfterCreateSteps.Fails)]
    [InlineData(CommunicationType.Message, AfterCreateSteps.DoesNotEnd)]
    [InlineData(CommunicationType.Email, AfterCreateSteps.Throws)]
    [InlineData(CommunicationType.Email, AfterCreateSteps.Fails)]
    [InlineData(CommunicationType.Email, AfterCreateSteps.DoesNotEnd)]
    public async Task AStepThatDoesNotFinish_LeavesTheAnswerAsItIs_WithOneRowAndOneWarning(CommunicationType type, string state)
    {
        var expected = await Service(restamp: null).SendAsync(FiledUnderTheInvoice(type), Caller(), CancellationToken.None);
        _log.Entries.Should().NotContain(e => e.Message.Contains("core-ancestor stamp"));
        (_creates, _sends) = (0, 0);

        var response = await Service(AfterCreateSteps.Of(state)).SendAsync(FiledUnderTheInvoice(type), Caller(), CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(30));

        response.CommunicationId.Should().Be(Row);
        response.Should().BeEquivalentTo(expected, o => o.Excluding(r => r.SentAt), "the step's outcome is not part of the answer");
        (_creates, _sends).Should().Be((1, 1));
        _log.Entries.Where(e => e.Message.Contains("core-ancestor stamp")).Should().ContainSingle().Which.Should().Match<LogEntry>(
            e => e.Level == LogLevel.Warning && e.Message.Contains(Row.ToString()) && !e.Message.Contains(AfterCreateSteps.FaultText));
    }

    private static SendCommunicationRequest FiledUnderTheInvoice(CommunicationType type) => new()
    {
        To = ["counsel@other.example"],
        Subject = "Invoice",
        Body = "Attached.",
        BodyFormat = BodyFormat.PlainText,
        CommunicationType = type,
        Associations = [new CommunicationAssociation { EntityType = "sprk_invoice", EntityId = Invoice, EntityName = "INV-1" }],
        CorrelationId = "corr-4948",
    };

    private static HttpContext Caller() => new DefaultHttpContext
    {
        User = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim("oid", SenderOid), new Claim("preferred_username", "user@contoso.com")], "test")),
    };

    private CommunicationService Service(CoreAncestorAfterWriteRestamp? restamp)
    {
        var options = Options.Create(new CommunicationOptions
        {
            ApprovedSenders = [new ApprovedSenderConfig { Email = "noreply@contoso.com", DisplayName = "Contoso", IsDefault = true }],
            DefaultMailbox = "noreply@contoso.com",
        });
        var validator = new ApprovedSenderValidator(
            options,
            new CommunicationAccountService(
                Mock.Of<IDataverseService>(), Mock.Of<IDataverseService>(), Mock.Of<IDistributedCache>(),
                NullLogger<CommunicationAccountService>.Instance),
            Mock.Of<IDistributedCache>(), NullLogger<ApprovedSenderValidator>.Instance);

        var entities = new Mock<IGenericEntityService>();
        entities.Setup(e => e.CreateAsync(It.Is<Entity>(c => c.LogicalName == "sprk_communication"), It.IsAny<CancellationToken>()))
            .Callback<Entity, CancellationToken>((e, _) =>
            {
                _creates++;
                _world.Store(e, Row);
            })
            .ReturnsAsync(Row);
        var communications = new Mock<ICommunicationDataverseService>();
        communications.Setup(c => c.QuerySystemUserByAzureAdOidAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Guid.Parse("49480000-0000-4000-8000-0000000000e2"));

        return new CommunicationService(
            new CommunicationChannelDispatcher([new Sender(this, CommunicationType.Email), new Sender(this, CommunicationType.Message)], []),
            validator, communications.Object, entities.Object, Mock.Of<IDocumentDataverseService>(),
            accountService: null!, jobSubmissionService: null!, Mock.Of<ICommunicationEnrichmentService>(), options,
            CoreAncestorResolverFixtures.WithAncestors(("sprk_regardingmatter", Matter)), new RecordOwnershipResolverDouble(), _log,
            restamp: restamp);
    }

    private sealed class Sender(CommunicationServiceAfterCreateStepTests test, CommunicationType type) : ICommunicationChannelSender
    {
        public CommunicationType SupportedType => type;

        public Task<ChannelSendResult> SendAsync(ChannelSendRequest request, CancellationToken cancellationToken = default)
        {
            test._sends++;
            return Task.FromResult(new ChannelSendResult { FromAddress = request.FromAddress });
        }
    }
}
