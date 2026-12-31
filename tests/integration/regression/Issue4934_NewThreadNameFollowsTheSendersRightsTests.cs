// GitHub #4934: a new thread's name follows the sender's own rights on the record. When a person's send creates the thread and the message
// has no stored name for the record the thread is anchored to, the thread takes the record's name only when the sender holds Read on that
// record; otherwise the neutral name. Driven through the real CommunicationService and ThreadResolver; rows are captured at the
// Dataverse boundary, which answers a lookup with its record's name as Dataverse does. Sends whose thread the post-send job creates are
// covered in CommunicationPostSendTests.

using FluentAssertions;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Channels;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Communication.Threads;
using Sprk.Bff.Api.Tests.Api.Communication;
using Sprk.Bff.Api.Tests.Services.Communication;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using Directory = Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

public sealed class Issue4934_NewThreadNameFollowsTheSendersRightsTests
{
    private static readonly Guid Matter = Guid.Parse("49340000-0000-4000-8000-000000000001");
    private static readonly Guid Invoice = Guid.Parse("49340000-0000-4000-8000-000000000002");
    private static readonly Guid Source = Guid.Parse("49340000-0000-4000-8000-000000000003");
    private const string MatterName = "Acme v Widgets";
    private const AccessRights ReadToo = AccessRights.Read | AccessRights.AppendTo;

    /// <summary>A Message joins its record's default thread, here a new one; an email with no groupable key takes the same path.</summary>
    [Theory]
    [InlineData(CommunicationType.Message, false)]
    [InlineData(CommunicationType.Message, true)]
    [InlineData(CommunicationType.Email, false)]
    [InlineData(CommunicationType.Email, true)]
    public async Task Send_WithoutReadOnTheRecord_CreatesItsDefaultThreadWithTheNeutralName(CommunicationType channel, bool unanswered)
    {
        var harness = new Harness();
        harness.Rights.Grant("sprk_matters", Matter, AccessRights.AppendTo);
        if (unanswered)
            harness.Rights.DoNotAnswer(Matter);

        var thread = await harness.SendAsync(FiledUnderTheMatter(channel));

        ShouldBeTheMattersThread(thread);
        ShouldBeNeutral(thread, "Messages");
    }

    /// <summary>#4953: the question for the thread's name (the second one) has a time limit; no answer in time gives the neutral name.</summary>
    [Theory]
    [InlineData(CommunicationType.Message)]
    [InlineData(CommunicationType.Email)]
    public async Task Send_WhoseThreadNameQuestionDoesNotEnd_Succeeds_AndCreatesTheThreadWithTheNeutralName(CommunicationType channel)
    {
        var harness = new Harness();
        harness.Rights.DoNotAnswer(Matter); // the first question, before the send: the message stores no name, so the thread asks
        harness.Rights.HangsFromQuestion = 2;

        var thread = await harness.SendAsync(FiledUnderTheMatter(channel)).WaitAsync(TimeSpan.FromSeconds(30));

        harness.Rights.Calls.Should().HaveCount(2, "the precondition: the question for the thread's name is the one that does not end");
        ShouldBeTheMattersThread(thread);
        ShouldBeNeutral(thread, "Messages");
    }

    [Fact]
    public async Task Send_ThatStartsAConversation_WithoutReadOnTheRecord_KeepsItsSubject_AndStoresNoRecordName()
    {
        var harness = new Harness { Key = ThreadKeyResolution.CreateNew };
        harness.Rights.Grant("sprk_matters", Matter, AccessRights.AppendTo);

        var thread = await harness.SendAsync(FiledUnderTheMatter(CommunicationType.Email));

        ShouldBeTheMattersThread(thread);
        ShouldBeNeutral(thread, "Settlement");
    }

    /// <summary>The message is filed under an invoice and carries its matter. The thread is the matter's, so Read on the matter counts.</summary>
    [Theory]
    [InlineData(CommunicationType.Message, AccessRights.AppendTo, false)]
    [InlineData(CommunicationType.Email, AccessRights.AppendTo, false)]
    [InlineData(CommunicationType.Message, ReadToo, true)]
    [InlineData(CommunicationType.Email, ReadToo, true)]
    public async Task Send_FiledUnderAnInvoiceTheSenderMayRead_NamesTheThreadOnlyWithReadOnItsMatter(
        CommunicationType channel, AccessRights onTheMatter, bool named)
    {
        var harness = new Harness();
        harness.Rights.Grant("sprk_invoices", Invoice, ReadToo);
        harness.Rights.Grant("sprk_matters", Matter, onTheMatter);

        var thread = await harness.SendAsync(Outgoing(channel) with { InheritRegardingFromCommunicationId = Source });

        ShouldBeTheMattersThread(thread);
        if (named)
            ShouldBeNamed(thread);
        else
            ShouldBeNeutral(thread, "Messages");
    }

    [Theory]
    [InlineData(CommunicationType.Message)]
    [InlineData(CommunicationType.Email)]
    public async Task Send_WithReadOnTheRecord_NamesTheThreadAfterIt(CommunicationType channel)
    {
        var harness = new Harness();
        harness.Rights.Grant("sprk_matters", Matter, ReadToo);

        ShouldBeNamed(await harness.SendAsync(FiledUnderTheMatter(channel)));
    }

    [Fact]
    public async Task Send_ByTheServerForNoPerson_NamesTheThreadAsBefore_AndAsksNobodysRights()
    {
        var harness = new Harness { SentByAPerson = false };

        ShouldBeNamed(await harness.SendAsync(Outgoing(CommunicationType.Email) with { InheritRegardingFromCommunicationId = Source }));
        harness.Rights.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task IncomingEmail_NamesTheThreadAsBefore()
    {
        var harness = new Harness();

        await harness.Threads().ResolveAndAssignThreadAsync(new ThreadResolutionRequest
        {
            CommunicationId = Source,
            ChannelType = CommunicationType.Email,
            Direction = CommunicationDirection.Incoming,
            Message = new NormalizedMessage { Direction = CommunicationDirection.Incoming },
        });

        ShouldBeNamed(harness.CreatedThread);
        harness.Rights.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task Send_IntoTheRecordsExistingThread_CreatesNone_AndNeverWritesItsName()
    {
        var harness = new Harness { ExistingDefault = Guid.NewGuid() };
        harness.Rights.Grant("sprk_matters", Matter, AccessRights.AppendTo);

        await harness.SendOnlyAsync(FiledUnderTheMatter(CommunicationType.Message));

        harness.Created.Should().NotContain(e => e.LogicalName == "sprk_communicationthread");
        harness.ThreadUpdates.Should().NotContain(fields => fields.ContainsKey("sprk_name") || fields.ContainsKey("sprk_regardingrecordname"));
    }

    private static void ShouldBeTheMattersThread(Entity thread) =>
        thread.GetAttributeValue<EntityReference>("sprk_regardingmatter")!.Id.Should().Be(Matter);

    private static void ShouldBeNamed(Entity thread)
    {
        ShouldBeTheMattersThread(thread);
        thread.GetAttributeValue<string>("sprk_name").Should().Be(MatterName);
        thread.GetAttributeValue<string>("sprk_regardingrecordname").Should().Be(MatterName);
    }

    private static void ShouldBeNeutral(Entity thread, string name)
    {
        thread.GetAttributeValue<string>("sprk_name").Should().Be(name);
        thread.Contains("sprk_regardingrecordname").Should().BeFalse();
        thread.Attributes.Values.OfType<EntityReference>().Should().OnlyContain(r => string.IsNullOrEmpty(r.Name));
    }

    private static SendCommunicationRequest Outgoing(CommunicationType channel) => new()
    {
        To = ["counsel@other.example"],
        Subject = "Settlement",
        Body = "<p>Noted.</p>",
        BodyFormat = BodyFormat.HTML,
        CommunicationType = channel,
        CorrelationId = "corr-4934",
    };

    private static SendCommunicationRequest FiledUnderTheMatter(CommunicationType channel) => Outgoing(channel) with
    {
        Associations = [new CommunicationAssociation { EntityType = "sprk_matter", EntityId = Matter }],
    };

    private sealed class Channel(CommunicationType type) : ICommunicationChannelSender
    {
        public CommunicationType SupportedType => type;

        public Task<ChannelSendResult> SendAsync(ChannelSendRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChannelSendResult { FromAddress = request.FromAddress });
    }

    private sealed class Key4934(CommunicationType type, ThreadKeyResolution answer) : IThreadKeyStrategy
    {
        public CommunicationType SupportedType => type;
        public Task<ThreadKeyResolution> ResolveAsync(ThreadResolutionRequest request, CancellationToken ct) => Task.FromResult(answer);
        public Task OnThreadCreatedAsync(Guid threadId, ThreadResolutionRequest request, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class Harness
    {
        private readonly Dictionary<(string Table, Guid Id), Entity> _rows = new()
        {
            [("sprk_matter", Matter)] = new Entity("sprk_matter", Matter) { ["sprk_mattername"] = MatterName, ["sprk_matternumber"] = "MAT-1" },
            [("sprk_invoice", Invoice)] = new Entity("sprk_invoice", Invoice) { ["sprk_name"] = "INV-1007" },
            [("sprk_communication", Source)] = new Entity("sprk_communication", Source)
            {
                ["sprk_isinternalonly"] = false,
                ["sprk_regardingmatter"] = new EntityReference("sprk_matter", Matter),
                ["sprk_regardinginvoice"] = new EntityReference("sprk_invoice", Invoice),
                ["sprk_regardingrecordid"] = Invoice.ToString("D"),
            },
        };

        private readonly Mock<IGenericEntityService> _entities = new(MockBehavior.Loose);

        public Harness()
        {
            _entities.Setup(e => e.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((Entity e, CancellationToken _) =>
                {
                    var id = Guid.NewGuid();
                    Created.Add(e);
                    _rows[(e.LogicalName, id)] = e;
                    return id;
                });
            _entities.Setup(e => e.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string table, Guid id, string[] _, CancellationToken _) => Read(table, id)!);
            _entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((QueryExpression q, CancellationToken _) => q.EntityName == "sprk_communicationthread" && ExistingDefault is { } id
                    ? new EntityCollection([new Entity("sprk_communicationthread", id)])
                    : new EntityCollection());
            _entities.Setup(e => e.UpdateAsync("sprk_communicationthread", It.IsAny<Guid>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
                .Callback((string _, Guid _, Dictionary<string, object> fields, CancellationToken _) => ThreadUpdates.Add(fields))
                .Returns(Task.CompletedTask);
        }

        /// <summary>What the signed-in sender holds; nothing by default.</summary>
        public RecordingProbe Rights { get; } = new();
        public bool SentByAPerson { get; init; } = true;
        public ThreadKeyResolution Key { get; init; } = ThreadKeyResolution.Skip;
        public Guid? ExistingDefault { get; init; }
        public List<Entity> Created { get; } = [];
        public List<Dictionary<string, object>> ThreadUpdates { get; } = [];
        public Entity CreatedThread => Created.Should().ContainSingle(e => e.LogicalName == "sprk_communicationthread").Subject;

        public ThreadResolver Threads() => new(
            [new Key4934(CommunicationType.Email, Key), new Key4934(CommunicationType.Message, Key)],
            _entities.Object, new RecordOwnershipResolverDouble(), NullLogger<ThreadResolver>.Instance);

        public async Task<Entity> SendAsync(SendCommunicationRequest request)
        {
            await SendOnlyAsync(request);
            return CreatedThread;
        }

        public Task SendOnlyAsync(SendCommunicationRequest request) => Service().SendAsync(request, SentByAPerson ? SignedInUser() : null);

        /// <summary>A stored row, its lookups carrying their record's name as a Dataverse read does.</summary>
        private Entity? Read(string table, Guid id)
        {
            if (!_rows.TryGetValue((table, id), out var row))
                return null;

            var answer = new Entity(table, id);
            foreach (var (column, value) in row.Attributes)
                answer[column] = value is EntityReference { LogicalName: "sprk_matter" } r
                    ? new EntityReference(r.LogicalName, r.Id) { Name = MatterName }
                    : value;
            return answer;
        }

        private CommunicationService Service()
        {
            var options = new CommunicationOptions
            {
                ApprovedSenders = [new ApprovedSenderConfig { Email = "noreply@contoso.com", DisplayName = "Contoso", IsDefault = true }],
                DefaultMailbox = "noreply@contoso.com",
            };
            var accounts = new CommunicationAccountService(
                Mock.Of<IDataverseService>(), Mock.Of<IDataverseService>(), Mock.Of<IDistributedCache>(),
                NullLogger<CommunicationAccountService>.Instance);
            var validator = new ApprovedSenderValidator(
                Options.Create(options), accounts, Mock.Of<IDistributedCache>(), NullLogger<ApprovedSenderValidator>.Instance);
            var communications = new Mock<ICommunicationDataverseService>(MockBehavior.Loose);
            communications.Setup(c => c.QuerySystemUserByAzureAdOidAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(Directory.CallerUserId);
            communications.Setup(c => c.QueryRecordTypeRefAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string table, CancellationToken _) =>
                    new Entity("sprk_recordtype_ref", Guid.NewGuid()) { ["sprk_recorddisplayname"] = table });

            return new CommunicationService(
                new CommunicationChannelDispatcher([new Channel(CommunicationType.Email), new Channel(CommunicationType.Message)], []),
                validator, communications.Object, _entities.Object,
                Mock.Of<IDocumentDataverseService>(), accountService: null!, jobSubmissionService: null!,
                Mock.Of<ICommunicationEnrichmentService>(), Options.Create(options), CoreAncestorResolverFixtures.Inert(),
                new RecordOwnershipResolverDouble(), NullLogger<CommunicationService>.Instance, threadResolver: Threads());
        }

        private Microsoft.AspNetCore.Http.HttpContext SignedInUser() => new Microsoft.AspNetCore.Http.DefaultHttpContext
        {
            RequestServices = new ServiceCollection().AddSingleton<CallerRecordAccessProbe>(Rights).BuildServiceProvider(),
            Request = { Headers = { Authorization = "Bearer caller-token" } },
            User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
                [
                    new System.Security.Claims.Claim("oid", Directory.CallerOid.ToString()),
                    new System.Security.Claims.Claim("preferred_username", "user@contoso.com"),
                ],
                "test")),
        };
    }
}
