// spaarke-ip-module-r1 task 032 (FR-17, ADR-024): the IP family and the IP right as regarding targets of the BFF's regarding
// writers. A To Do, a task (sprk_event) and a communication created regarding a right carry the right's typed lookup, the
// ADR-024 pair (id, name, url, the sprk_recordtype_ref type, and the number where the writer is given one) and the family stamp
// (sprk_regardingipfamily, copied from the right in one hop). Both RegardingLookupMap copies list the two targets and agree on
// their lookups. Negative: a To Do that already names one IP lookup refuses a second (ADR-024: one entity-specific lookup).

using System.Net;
using System.Reflection;
using FluentAssertions;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Graph;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Handlers;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Workspace;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Communication;

public class IpRegardingTargetTests
{
    private const string FamilyTable = "sprk_ipfamily";
    private const string RightTable = "sprk_ipright";
    private const string FamilyLookup = "sprk_regardingipfamily";
    private const string RightLookup = "sprk_regardingipright";

    private static readonly Guid Family = Guid.Parse("a0320000-0000-4000-8000-0000000000f1");
    private static readonly Guid Right = Guid.Parse("A0320000-0000-4000-8000-0000000000A1");
    private static readonly Guid RightType = Guid.Parse("a0320000-0000-4000-8000-00000000007e");
    private static readonly Guid ActingUser = Guid.Parse("a0320000-0000-4000-8000-0000000000c1");
    private const string RightName = "Hinge for a folding table";

    // ── Both RegardingLookupMap copies ───────────────────────────────────────────────────────────────────────────────

    private static IReadOnlyDictionary<string, (string LookupField, string EntitySetName)> CommunicationMap()
    {
        var field = typeof(CommunicationService).GetField("RegardingLookupMap", BindingFlags.NonPublic | BindingFlags.Static);
        field.Should().NotBeNull("CommunicationService owns the regarding lookup contract (RegardingLookupMap)");
        return (IReadOnlyDictionary<string, (string, string)>)field!.GetValue(null)!;
    }

    [Theory]
    [InlineData(FamilyTable, FamilyLookup, "sprk_ipfamilies")]
    [InlineData(RightTable, RightLookup, "sprk_iprights")]
    public void BothRegardingLookupMapCopies_ListTheIpTarget_WithItsLookupAndEntitySet(string table, string lookup, string entitySet)
    {
        CommunicationMap().Should().ContainKey(table);
        CommunicationMap()[table].Should().Be((lookup, entitySet));

        EmailDraftToolHandler.RegardingLookupColumns.Should().ContainKey(table);
        EmailDraftToolHandler.RegardingLookupColumns[table].Should().Be(lookup);
    }

    [Fact]
    public void TheTwoCopies_AgreeOnEveryIpKey_EitherOneHolds()
    {
        // Fails when one copy gains or changes an IP entry the other lacks (the drift the "update both" rule exists for).
        var communication = CommunicationMap();
        var ipKeys = communication.Keys.Concat(EmailDraftToolHandler.RegardingLookupColumns.Keys)
            .Where(k => k.StartsWith("sprk_ip", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        ipKeys.Should().BeEquivalentTo([FamilyTable, RightTable]);
        foreach (var key in ipKeys)
        {
            EmailDraftToolHandler.RegardingLookupColumns.Should().ContainKey(key);
            communication.Should().ContainKey(key);
            EmailDraftToolHandler.RegardingLookupColumns[key].Should().Be(communication[key].LookupField, $"both copies map {key} alike");
        }
    }

    // ── A To Do (TodoRegardingBuilder) ───────────────────────────────────────────────────────────────────────────────

    private static Mock<ICommunicationDataverseService> RecordTypes()
    {
        var recordTypes = new Mock<ICommunicationDataverseService>(MockBehavior.Loose);
        recordTypes.Setup(c => c.QueryRecordTypeRefAsync(RightTable, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Entity("sprk_recordtype_ref", RightType) { ["sprk_recorddisplayname"] = "IP Right" });
        return recordTypes;
    }

    /// <summary>A resolver whose right rows carry <see cref="Family"/> (in <c>sprk_familyid</c>, the right's root column).</summary>
    private static CoreAncestorResolver RightsOfTheFamily() => CoreAncestorResolverFixtures.WithAncestors((FamilyLookup, Family));

    private static TodoRegardingBuilder Builder() =>
        new(RecordTypes().Object, RightsOfTheFamily(), Mock.Of<ILogger<TodoRegardingBuilder>>());

    [Fact]
    public async Task AToDoRegardingARight_GetsTheRightsLookup_TheWholePair_AndTheFamilyStamp()
    {
        var todo = new Entity("sprk_todo");

        await Builder().ApplyResolverFieldsAsync(todo, RightTable, Right, RightName, regardingRecordNumber: "P-0042");

        todo.GetAttributeValue<EntityReference>(RightLookup).Should().BeEquivalentTo(
            new { LogicalName = RightTable, Id = Right }, o => o.ExcludingMissingMembers());
        todo["sprk_regardingrecordid"].Should().Be(Right.ToString("D").ToLowerInvariant(), "ADR-044: bare lowercase");
        todo["sprk_regardingrecordname"].Should().Be(RightName);
        todo["sprk_regardingrecordurl"].Should().Be($"/main.aspx?pagetype=entityrecord&etn=sprk_ipright&id={Right.ToString("D").ToLowerInvariant()}");
        todo["sprk_regardingrecordnumber"].Should().Be("P-0042");
        todo.GetAttributeValue<EntityReference>("sprk_regardingrecordtype").Id.Should().Be(RightType);
        todo.GetAttributeValue<EntityReference>(FamilyLookup).Should().BeEquivalentTo(
            new { LogicalName = FamilyTable, Id = Family }, o => o.ExcludingMissingMembers(),
            "the family stamp is copied from the right in one hop (ADR-034)");
    }

    [Fact]
    public async Task AToDoRegardingAFamily_GetsTheFamilyLookup_AndNoRightLookup()
    {
        var todo = new Entity("sprk_todo");

        await Builder().ApplyResolverFieldsAsync(todo, FamilyTable, Family, "Folding furniture family");

        todo.GetAttributeValue<EntityReference>(FamilyLookup).Id.Should().Be(Family);
        todo.Attributes.Should().NotContainKey(RightLookup);
        todo["sprk_regardingrecordid"].Should().Be(Family.ToString("D"));
    }

    [Theory]
    [InlineData(FamilyLookup, FamilyTable, RightTable)]
    [InlineData(RightLookup, RightTable, FamilyTable)]
    public async Task AToDoNamingOneIpLookup_RefusesASecond_OnlyOneEntitySpecificLookup(
        string alreadySet, string alreadyTable, string secondTable)
    {
        var todo = new Entity("sprk_todo") { [alreadySet] = new EntityReference(alreadyTable, Guid.NewGuid()) };

        var act = () => Builder().ApplyResolverFieldsAsync(todo, secondTable, Guid.NewGuid(), "x");

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*at most one specific regarding lookup*");
        todo.Attributes.Should().NotContainKey("sprk_regardingrecordid", "nothing of the second regarding is written");
    }

    // ── A task (sprk_event, TaskActionCore) ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ATaskRegardingARight_IsCreated_WithTheRightsLookup_ThePair_AndTheFamilyStamp_AndAskedAboutBoth()
    {
        var entities = new Mock<IGenericEntityService>();
        var created = new List<Entity>();
        entities.Setup(e => e.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .Callback<Entity, CancellationToken>((e, _) => created.Add(e))
            .ReturnsAsync(Guid.NewGuid());
        entities.Setup(e => e.RetrieveAsync(RightTable, Right, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Entity(RightTable, Right) { ["sprk_name"] = RightName });
        var ownership = new RecordOwnershipResolverDouble();

        var core = new TaskActionCore(
            entities.Object, RightsOfTheFamily(), ownership, IdentityNormalizationFixtures.WithContact(null).Object,
            RecordTypes().Object, Mock.Of<ILogger<TaskActionCore>>(), new Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping.StampWorld().AfterWriteRestamp);

        TaskActionCore.RegardingRefusalOf(RightTable, Right).Should().BeNull("sprk_event has a regarding column for the right");

        var id = await core.CreateAsync(
            new TaskActionInput("File the response", null, null, Right, RightTable, null, ActingUserId: ActingUser),
            CancellationToken.None);

        id.Should().NotBe(Guid.Empty);
        var task = created.Should().ContainSingle().Subject;
        task.GetAttributeValue<EntityReference>(RightLookup).Id.Should().Be(Right);
        task["sprk_regardingrecordid"].Should().Be(Right.ToString("D").ToLowerInvariant());
        task["sprk_regardingrecordname"].Should().Be(RightName, "the right's name comes from the one display-name map");
        task["sprk_regardingrecordurl"].Should().Be($"/main.aspx?pagetype=entityrecord&etn=sprk_ipright&id={Right.ToString("D").ToLowerInvariant()}");
        task.GetAttributeValue<EntityReference>("sprk_regardingrecordtype").Id.Should().Be(RightType);
        task.GetAttributeValue<EntityReference>(FamilyLookup).Id.Should().Be(Family);
        ownership.Requests.Should().ContainSingle().Which.Parents.Should().Contain(
            [new RecordOwnershipParent(FamilyTable, Family), new RecordOwnershipParent(RightTable, Right)],
            "the owner follows the family and the right, as the secure-child reconciler asks the written row");
    }

    // ── A communication (CommunicationService association) ───────────────────────────────────────────────────────────

    [Fact]
    public async Task ACommunicationAssociatedWithARight_GetsTheRightsLookup_ThePair_AndTheFamilyStamp()
    {
        Entity? captured = null;
        var entities = new Mock<IGenericEntityService>();
        entities.Setup(ds => ds.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .Callback<Entity, CancellationToken>((e, _) => captured = e)
            .ReturnsAsync(Guid.NewGuid());

        var request = new SendCommunicationRequest
        {
            To = new[] { "recipient@example.com" },
            Subject = "Office action response",
            Body = "<p>Body</p>",
            BodyFormat = BodyFormat.HTML,
            CommunicationType = CommunicationType.Email,
            Associations = new[]
            {
                new CommunicationAssociation
                {
                    EntityType = RightTable, EntityId = Right, EntityName = RightName,
                    EntityUrl = "https://example.invalid/anything",
                },
            },
            CorrelationId = "ip-032",
        };

        await CommunicationServiceWith(entities, RightsOfTheFamily()).SendAsync(request);

        captured.Should().NotBeNull();
        captured!.GetAttributeValue<EntityReference>(RightLookup).Id.Should().Be(Right);
        captured["sprk_regardingrecordid"].Should().Be(Right.ToString());
        captured["sprk_regardingrecordname"].Should().Be(RightName);
        captured["sprk_regardingrecordurl"].Should().Be(
            InvoiceFamilyCoreRecordGuard.CanonicalRecordUrl(RightTable, Right), "the url is the right's own, never the request's text");
        captured.GetAttributeValue<EntityReference>(FamilyLookup).Id.Should().Be(Family, "the family stamp, copied from the right");
    }

    // ── uac-r2 review F4: the external-plane thread post refuses an IP record itself ─────────────────────────────────────

    private static Sprk.Bff.Api.Infrastructure.ExternalAccess.CallerPrincipal Author() => new()
    {
        Plane = Sprk.Bff.Api.Infrastructure.ExternalAccess.CallerPrincipalPlane.Workforce,
        ContactId = Guid.NewGuid(),
        SystemUserId = ActingUser,
        Email = "author@example.com",
        ProjectAccess = Array.Empty<Sprk.Bff.Api.Infrastructure.ExternalAccess.CallerProjectAccess>(),
    };

    [Theory]
    [InlineData(FamilyTable)]
    [InlineData(RightTable)]
    [InlineData("sprk_iprightlink")]
    public async Task TheExternalThreadPost_RefusesAnIpRecord_WithItsValidation400_AndWritesNothing(string table)
    {
        // MUST FIRE. Before the fix the IP family and right passed RegardingLookupMap (task 032 added them) and were written.
        var entities = new Mock<IGenericEntityService>();

        var act = () => CommunicationServiceWith(entities, RightsOfTheFamily())
            .PostToRecordThreadAsync(table, Right, "hello", Author(), CancellationToken.None);

        var refusal = (await act.Should().ThrowAsync<Sprk.Bff.Api.Infrastructure.Exceptions.SdapProblemException>()).Which;
        refusal.StatusCode.Should().Be(400);
        refusal.Code.Should().Be("VALIDATION_ERROR");
        entities.Verify(e => e.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public void TheExternalThreadPostRefusal_NamesExactlyTheIpTargetsOfTheMap_SoAMatterStillPosts()
    {
        // MUST NOT FIRE: of every regarding type the post accepts, only the two IP targets are refused (a matter, a project,
        // a work assignment, an invoice, ... post as before; the matter post itself is pinned by
        // DirectMessageRecipientStampTests' PostToRecordThreadAsync("sprk_matter", ...) case).
        CommunicationMap().Keys.Where(CommunicationService.IsNeverAnExternalThreadPostTarget)
            .Should().BeEquivalentTo([FamilyTable, RightTable]);
        CommunicationService.IsNeverAnExternalThreadPostTarget("sprk_matter").Should().BeFalse();
    }

    [Fact]
    public async Task TheExternalThreadPost_ToAMatter_PassesTheTypeCheck_AndIsWritten()
    {
        // MUST NOT FIRE, end to end: a matter post gets past the regarding check and the row is created.
        var entities = new Mock<IGenericEntityService>();
        entities.Setup(e => e.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>())).ReturnsAsync(Guid.NewGuid());

        try
        {
            await CommunicationServiceWith(entities, CoreAncestorResolverFixtures.Inert())
                .PostToRecordThreadAsync("sprk_matter", Guid.NewGuid(), "hello", Author(), CancellationToken.None);
        }
        catch (Sprk.Bff.Api.Infrastructure.Exceptions.SdapProblemException ex) when (ex.StatusCode != 400)
        {
            // A later step of this bare harness (thread filing) may refuse; the type check is what this pins.
        }

        entities.Verify(e => e.CreateAsync(It.Is<Entity>(x => x.LogicalName == "sprk_communication"), It.IsAny<CancellationToken>()), Times.Once);
    }

    private static CommunicationService CommunicationServiceWith(Mock<IGenericEntityService> entities, CoreAncestorResolver ancestors)
    {
        var options = new CommunicationOptions
        {
            ApprovedSenders = new[] { new ApprovedSenderConfig { Email = "noreply@contoso.com", DisplayName = "Contoso", IsDefault = true } },
            DefaultMailbox = "noreply@contoso.com",
        };
        var accountService = new CommunicationAccountService(
            Mock.Of<IDataverseService>(), Mock.Of<IDataverseService>(), Mock.Of<IDistributedCache>(),
            Mock.Of<ILogger<CommunicationAccountService>>());
        var senderValidator = new ApprovedSenderValidator(
            Options.Create(options), accountService, Mock.Of<IDistributedCache>(), Mock.Of<ILogger<ApprovedSenderValidator>>());
        var graph = new Mock<IGraphClientFactory>();
        graph.Setup(f => f.ForApp()).Returns(MockGraphClient());
        var fakeGraphFactory = Mock.Of<IGraphClientFactory>();
        var speFileStore = new SpeFileStore(
            new ContainerOperations(fakeGraphFactory, TestSpeOwnership.AllowAll(fakeGraphFactory), Mock.Of<ILogger<ContainerOperations>>()),
            new DriveItemOperations(fakeGraphFactory, TestSpeOwnership.AllowAll(fakeGraphFactory), Mock.Of<ILogger<DriveItemOperations>>()),
            new UploadSessionManager(fakeGraphFactory, TestSpeOwnership.AllowAll(fakeGraphFactory), Mock.Of<IHttpClientFactory>(), Mock.Of<ILogger<UploadSessionManager>>()),
            new UserOperations(fakeGraphFactory, Mock.Of<ILogger<UserOperations>>()));

        return new CommunicationService(
            CommunicationChannelTestFactory.CreateDispatcher(graph.Object, new EmlGenerationService(Mock.Of<ILogger<EmlGenerationService>>())),
            senderValidator,
            Mock.Of<ICommunicationDataverseService>(),
            entities.Object,
            Mock.Of<IDocumentDataverseService>(),
            null!,
            null!,
            Mock.Of<ICommunicationEnrichmentService>(),
            Options.Create(options),
            ancestors,
            new RecordOwnershipResolverDouble(),
            Mock.Of<ILogger<CommunicationService>>(),
            scopeFactory: SpeScopeFactoryStub.Create(speFileStore));
    }

    private static GraphServiceClient MockGraphClient()
    {
        var handler = new AcceptedHandler();
        var httpClient = new HttpClient(handler);
        return new GraphServiceClient(httpClient);
    }

    private sealed class AcceptedHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.Accepted));
    }
}
