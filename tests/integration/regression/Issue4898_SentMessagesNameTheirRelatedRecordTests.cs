// GitHub #4898: a Message or email that was sent and filed under a record had no record type and no record number, and a name only when
// the caller gave one, so the form's Related Record box was empty. The send now completes the ADR-024 resolver fields as incoming
// association does. Driven through the real CommunicationService send; the row it creates is captured at the Dataverse boundary.

using FluentAssertions;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Channels;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Tests.Api.Communication;
using Sprk.Bff.Api.Tests.Services.Communication;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using Directory = Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

public sealed class Issue4898_SentMessagesNameTheirRelatedRecordTests
{
    private static readonly Guid Matter = Guid.Parse("48980000-0000-4000-8000-000000000001");
    private static readonly Guid Person = Guid.Parse("48980000-0000-4000-8000-000000000003");
    private static readonly Guid Source = Guid.Parse("48980000-0000-4000-8000-000000000004");
    private static readonly Guid Thread = Guid.Parse("48980000-0000-4000-8000-000000000005");
    private static readonly Guid MatterType = Guid.Parse("48980000-0000-4000-8000-000000000006");
    private static readonly Guid ContactType = Guid.Parse("48980000-0000-4000-8000-000000000007");
    private static readonly Guid Todo = Guid.Parse("48980000-0000-4000-8000-000000000008");

    [Fact]
    public async Task Send_FiledUnderAMatterByIdOnly_StoresItsTypeNameNumberAndUrl()
    {
        var row = await new Harness().SendAsync(To("sprk_matter", Matter));

        ShouldNameTheMatter(row);
    }

    [Fact]
    public async Task Send_IntoAThreadThatHasNoRecordName_StoresTheTypeNameNumberAndUrlOfItsMatter()
    {
        var harness = new Harness();
        harness.Rows[("sprk_communicationthread", Thread)] = new Entity("sprk_communicationthread", Thread)
        {
            ["sprk_regardingmatter"] = new EntityReference("sprk_matter", Matter),
        };

        var row = await harness.SendAsync(Email() with { ThreadId = Thread });

        ShouldNameTheMatter(row);
    }

    [Fact]
    public async Task Reply_ToAMessageSentBeforeTheFix_StoresTheTypeNameNumberAndUrlItsSourceLacks()
    {
        var harness = new Harness();
        harness.Rows[("sprk_communication", Source)] = new Entity("sprk_communication", Source)
        {
            ["sprk_isinternalonly"] = false,
            ["sprk_regardingmatter"] = new EntityReference("sprk_matter", Matter),
            ["sprk_regardingrecordid"] = Matter.ToString("D"),
        };

        var row = await harness.SendAsync(Email() with { InheritRegardingFromCommunicationId = Source });

        ShouldNameTheMatter(row);
    }

    [Fact]
    public async Task Send_WithACallerNameThatIsNotTheRecordsName_StoresTheRecordsOwnName()
    {
        var row = await new Harness().SendAsync(To("sprk_matter", Matter, name: "MAT-000123"));

        ShouldNameTheMatter(row);
    }

    [Fact]
    public async Task Send_FiledUnderAContact_StoresTheTypeAndName_AndNoNumber()
    {
        var row = await new Harness().SendAsync(To("contact", Person));

        row.GetAttributeValue<EntityReference>("sprk_regardingrecordtype")!.Id.Should().Be(ContactType);
        row.GetAttributeValue<string>("sprk_regardingrecordname").Should().Be("Kim Example");
        row.Contains("sprk_regardingrecordnumber").Should().BeFalse("a contact has no reference number");
    }

    [Fact]
    public async Task Send_WhenTheRecordCannotBeRead_IsStillSent_AndKeepsTheCallersName()
    {
        var harness = new Harness { RecordFault = new TimeoutException() };

        var row = await harness.SendAsync(To("sprk_matter", Matter, name: "Acme Corp"));

        harness.Sent.Should().Be(1);
        row.GetAttributeValue<EntityReference>("sprk_regardingrecordtype")!.Id.Should().Be(MatterType);
        row.GetAttributeValue<string>("sprk_regardingrecordname").Should().Be("Acme Corp");
        row.Contains("sprk_regardingrecordnumber").Should().BeFalse();
    }

    [Fact]
    public async Task Send_WhenTheRecordTypeCannotBeRead_IsStillSent_AndTheRowKeepsWhatItHad()
    {
        var harness = new Harness { CatalogFault = new TimeoutException() };

        var row = await harness.SendAsync(To("sprk_matter", Matter, name: "Acme Corp"));

        harness.Sent.Should().Be(1);
        row.GetAttributeValue<EntityReference>("sprk_regardingmatter")!.Id.Should().Be(Matter);
        row.GetAttributeValue<string>("sprk_regardingrecordid").Should().Be(Matter.ToString("D"));
        row.GetAttributeValue<string>("sprk_regardingrecordname").Should().Be("Acme Corp");
        row.Contains("sprk_regardingrecordtype").Should().BeFalse();
    }

    [Fact]
    public async Task Send_ForATableWithNoRegardingLookup_WritesNoType_SoItsFilesAreStoredAsBefore()
    {
        // The type may be written only beside a typed lookup: a pair with a type and no lookup would be followed by the container rule.
        var row = await new Harness().SendAsync(To("sprk_todo", Todo));

        row.GetAttributeValue<string>("sprk_regardingrecordid").Should().Be(Todo.ToString("D"));
        row.Contains("sprk_regardingrecordtype").Should().BeFalse();
    }

    [Fact]
    public async Task Send_WhenTheRecordsNameAndNumberAreLongerThanTheColumns_CutsThemToFit()
    {
        var harness = new Harness();
        harness.Rows[("sprk_matter", Matter)] = new Entity("sprk_matter", Matter)
        {
            ["sprk_mattername"] = new string('n', 300),
            ["sprk_matternumber"] = new string('1', 300),
        };

        var row = await harness.SendAsync(To("sprk_matter", Matter));

        row.GetAttributeValue<string>("sprk_regardingrecordname").Should().Be(new string('n', 100));
        row.GetAttributeValue<string>("sprk_regardingrecordnumber").Should().Be(new string('1', 100));
    }

    /// <summary>Name and number follow the sender's own rights on the record: held AppendTo alone, or a question that got no answer.</summary>
    [Theory]
    [InlineData("association", false)]
    [InlineData("association", true)]
    [InlineData("thread", false)]
    [InlineData("reply", false)]
    public async Task Send_ByAPersonWithoutReadOnTheRecord_IsSent_WithItsTypeAndUrl_AndNoNameOrNumber(string filedBy, bool unanswered)
    {
        var harness = new Harness();
        harness.Rights.Grant("sprk_matters", Matter, AccessRights.AppendTo);
        if (unanswered)
            harness.Rights.DoNotAnswer(Matter);
        harness.Rows[("sprk_communicationthread", Thread)] = new Entity("sprk_communicationthread", Thread)
        {
            ["sprk_regardingmatter"] = new EntityReference("sprk_matter", Matter),
        };
        harness.Rows[("sprk_communication", Source)] = new Entity("sprk_communication", Source)
        {
            ["sprk_isinternalonly"] = false,
            ["sprk_regardingmatter"] = new EntityReference("sprk_matter", Matter),
            ["sprk_regardingrecordid"] = Matter.ToString("D"),
        };

        var row = await harness.SendAsync(filedBy switch
        {
            "association" => To("sprk_matter", Matter),
            "thread" => Email() with { ThreadId = Thread },
            _ => Email() with { InheritRegardingFromCommunicationId = Source },
        });

        harness.Sent.Should().Be(1);
        row.GetAttributeValue<EntityReference>("sprk_regardingmatter")!.Id.Should().Be(Matter);
        row.GetAttributeValue<EntityReference>("sprk_regardingrecordtype")!.Id.Should().Be(MatterType);
        row.GetAttributeValue<string>("sprk_regardingrecordid").Should().Be(Matter.ToString("D"));
        row.GetAttributeValue<string>("sprk_regardingrecordurl").Should().NotBeNullOrEmpty();
        row.GetAttributeValue<string>("sprk_regardingrecordname").Should().BeNullOrEmpty();
        row.GetAttributeValue<string>("sprk_regardingrecordnumber").Should().BeNullOrEmpty();
        harness.MatterNameReads.Should().Be(0);
    }

    [Fact]
    public async Task Send_ByAPersonWithoutReadOnTheRecord_KeepsTheNameTheyGave()
    {
        var harness = new Harness();
        harness.Rights.Grant("sprk_matters", Matter, AccessRights.AppendTo);

        var row = await harness.SendAsync(To("sprk_matter", Matter, name: "My label"));

        row.GetAttributeValue<string>("sprk_regardingrecordname").Should().Be("My label");
        row.GetAttributeValue<string>("sprk_regardingrecordnumber").Should().BeNullOrEmpty();
    }

    [Fact]
    public async Task Send_ByTheServerForNoPerson_StoresTheTypeNameNumberAndUrl()
    {
        var harness = new Harness { SentByAPerson = false };

        ShouldNameTheMatter(await harness.SendAsync(To("sprk_matter", Matter)));
        harness.Rights.Calls.Should().BeEmpty();
    }

    private static void ShouldNameTheMatter(Entity row)
    {
        row.GetAttributeValue<EntityReference>("sprk_regardingmatter")!.Id.Should().Be(Matter);
        row.GetAttributeValue<string>("sprk_regardingrecordid").Should().Be(Matter.ToString("D"));
        var type = row.GetAttributeValue<EntityReference>("sprk_regardingrecordtype");
        type.Should().NotBeNull("the Related Record box shows nothing without the record type");
        type!.LogicalName.Should().Be("sprk_recordtype_ref");
        type.Id.Should().Be(MatterType);
        row.GetAttributeValue<string>("sprk_regardingrecordname").Should().Be("Acme Corp");
        row.GetAttributeValue<string>("sprk_regardingrecordnumber").Should().Be("MAT-000123");
        row.GetAttributeValue<string>("sprk_regardingrecordurl").Should()
            .Be(RegardingRecordType.BuildRecordUrl("sprk_matter", Matter.ToString("D")));
    }

    private static SendCommunicationRequest Email() => new()
    {
        To = ["counsel@other.example"],
        Subject = "Settlement",
        Body = "<p>Noted.</p>",
        BodyFormat = BodyFormat.HTML,
        CommunicationType = CommunicationType.Email,
        CorrelationId = "corr-4898",
    };

    private static SendCommunicationRequest To(string table, Guid id, string? name = null) => Email() with
    {
        Associations = [new CommunicationAssociation { EntityType = table, EntityId = id, EntityName = name }],
    };

    private sealed class Harness : ICommunicationChannelSender
    {
        private readonly List<Entity> _created = [];

        public Harness()
        {
            Rights.Grant("sprk_matters", Matter, AccessRights.Read | AccessRights.AppendTo);
            Rights.Grant("contacts", Person, AccessRights.Read | AccessRights.AppendTo);
        }

        /// <summary>What the signed-in sender holds; both records readable by default.</summary>
        public RecordingProbe Rights { get; } = new();

        public bool SentByAPerson { get; init; } = true;

        /// <summary>App-only reads of the matter's name.</summary>
        public int MatterNameReads { get; private set; }

        public Dictionary<(string Table, Guid Id), Entity> Rows { get; } = new()
        {
            [("sprk_matter", Matter)] = new Entity("sprk_matter", Matter)
            {
                ["sprk_mattername"] = "Acme Corp",
                ["sprk_matternumber"] = "MAT-000123",
            },
            [("contact", Person)] = new Entity("contact", Person) { ["fullname"] = "Kim Example" },
        };

        /// <summary>Thrown by a read of the matter itself.</summary>
        public Exception? RecordFault { get; init; }

        /// <summary>Thrown by a read of the record type catalog.</summary>
        public Exception? CatalogFault { get; init; }

        public int Sent { get; private set; }

        public CommunicationType SupportedType => CommunicationType.Email;

        public Task<ChannelSendResult> SendAsync(ChannelSendRequest request, CancellationToken cancellationToken = default)
        {
            Sent++;
            return Task.FromResult(new ChannelSendResult { FromAddress = request.FromAddress });
        }

        public async Task<Entity> SendAsync(SendCommunicationRequest request)
        {
            await Service().SendAsync(request, SentByAPerson ? SignedInUser() : null);
            return _created.Should().ContainSingle(e => e.LogicalName == "sprk_communication").Subject;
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

            var entities = new Mock<IGenericEntityService>(MockBehavior.Loose);
            entities.Setup(e => e.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
                .Callback<Entity, CancellationToken>((e, _) => _created.Add(e))
                .ReturnsAsync(Guid.NewGuid);
            entities.Setup(e => e.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .Returns((string table, Guid id, string[] columns, CancellationToken _) =>
                {
                    if (table == "sprk_matter" && columns.Contains("sprk_mattername"))
                        MatterNameReads++;
                    return table == "sprk_matter" && RecordFault is { } fault
                        ? Task.FromException<Entity>(fault)
                        : Task.FromResult(Rows.GetValueOrDefault((table, id))!);
                });

            var communications = new Mock<ICommunicationDataverseService>(MockBehavior.Loose);
            communications.Setup(c => c.QuerySystemUserByAzureAdOidAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(Directory.CallerUserId);
            communications.Setup(c => c.QueryRecordTypeRefAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Returns((string table, CancellationToken _) => CatalogFault is { } fault
                    ? Task.FromException<Entity?>(fault)
                    : Task.FromResult(CatalogRow(table)));

            return new CommunicationService(
                new CommunicationChannelDispatcher([this], []), validator, communications.Object, entities.Object,
                Mock.Of<IDocumentDataverseService>(), accountService: null!, jobSubmissionService: null!,
                Mock.Of<ICommunicationEnrichmentService>(), Options.Create(options), CoreAncestorResolverFixtures.Inert(),
                Directory.Standard().WithOrdinaryRoot("sprk_matter", Matter).Resolver(),
                NullLogger<CommunicationService>.Instance);
        }

        private static Entity? CatalogRow(string table) => table switch
        {
            "sprk_matter" => new Entity("sprk_recordtype_ref", MatterType)
            {
                ["sprk_recorddisplayname"] = "Matter",
                [RegardingRecordType.RecordNumberFieldColumn] = "sprk_matternumber",
            },
            "contact" => new Entity("sprk_recordtype_ref", ContactType) { ["sprk_recorddisplayname"] = "Contact" },
            _ => new Entity("sprk_recordtype_ref", Guid.NewGuid()) { ["sprk_recorddisplayname"] = table },
        };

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
