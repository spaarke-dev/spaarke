// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/Communication/**`
//   - Justification: #4311 (owner decision 2026-12-15): a communication records its own narrowing, so the stamp path gives it no
//     bare parents' value (task 189's fence). The outbound send decides a NEW communication's Access Permission and its record for
//     its create, by the one document decision (CommunicationService.ApplyNewCommunicationAccessPermissionAsync).
//
// The REAL CommunicationService (shared-mailbox send, as OutboundCommunicationRow sends) with the REAL CoreAncestorResolver over
// SecureChildShareWorld (an in-memory Dataverse that evaluates each query). Doubles are module boundaries only (ADR-038 §4): Graph,
// the sender validator's stores and the owner resolver.

using System.Net;
using FluentAssertions;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Graph;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Tests.DataMutation.ExternalAccess;
using Sprk.Bff.Api.Tests.Services.Communication;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Communication;

public sealed class OutboundCommunicationAccessPermissionTests
{
    private const string Mailbox = "noreply@contoso.com";
    private const string Column = InheritedAccessPermission.Column;

    private readonly SecureChildShareWorld _world = SecureChildShareWorld.Standard();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ASendFiledUnderARestrictedMatter_IsCreatedRestricted(bool recordColumn)
    {
        // Must fire: the value is decided for the create (before #4311 the stamp path put it there; under the fence it would be
        // missing). With the record column the decision's record rides the same create; without it, nothing names the column.
        var matter = Root(InheritedAccessPermission.Restricted);

        var row = await SendAsync(matter, recordColumn);

        row.GetAttributeValue<OptionSetValue>(Column)!.Value.Should().Be(InheritedAccessPermission.Restricted);
        if (recordColumn)
        {
            var (record, unreadable) = AccessInheritance.Parse(row.GetAttributeValue<string>(AccessInheritance.Column));
            unreadable.Should().BeFalse();
            record!.OwnPermission.Should().BeNull("a new row's inherited value is not its own");
            record.FloorPermission.Should().Be(InheritedAccessPermission.Restricted);
            record.Parents.Should().Contain($"sprk_matter:{matter:D}");
        }
        else
        {
            row.Contains(AccessInheritance.Column).Should().BeFalse("this environment has no record column");
        }
    }

    [Fact]
    public async Task ASendFiledUnderAStandardMatter_IsCreatedStandard_WithItsRecord()
    {
        // Must not fire: nothing stricter than its parents.
        var matter = Root(InheritedAccessPermission.Standard);

        var row = await SendAsync(matter, recordColumn: true);

        row.GetAttributeValue<OptionSetValue>(Column)!.Value.Should().Be(InheritedAccessPermission.Standard);
        AccessInheritance.Parse(row.GetAttributeValue<string>(AccessInheritance.Column)).Value!.OwnPermission.Should().BeNull();
    }

    private Guid Root(int value)
    {
        var id = Guid.NewGuid();
        _world.OrdinaryRoot("sprk_matter", id);
        _world.Set("sprk_matter", id, Column, new OptionSetValue(value));
        return id;
    }

    private async Task<Entity> SendAsync(Guid matter, bool recordColumn)
    {
        Entity? written = null;
        var entityService = new Mock<IGenericEntityService>();
        entityService
            .Setup(s => s.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .Callback<Entity, CancellationToken>((entity, _) =>
            {
                if (entity.LogicalName == "sprk_communication")
                    written = entity;
            })
            .ReturnsAsync(Guid.NewGuid());

        var graph = new Mock<IGraphClientFactory>();
        graph.Setup(f => f.ForApp()).Returns(new GraphServiceClient(new HttpClient(new AcceptedHandler())));
        var options = new CommunicationOptions
        {
            ApprovedSenders = [new ApprovedSenderConfig { Email = Mailbox, DisplayName = "Contoso", IsDefault = true }],
            DefaultMailbox = Mailbox,
        };
        var senderValidator = new ApprovedSenderValidator(
            Options.Create(options),
            new CommunicationAccountService(
                Mock.Of<IDataverseService>(), Mock.Of<IDataverseService>(), Mock.Of<IDistributedCache>(),
                NullLogger<CommunicationAccountService>.Instance),
            Mock.Of<IDistributedCache>(),
            NullLogger<ApprovedSenderValidator>.Instance);

        var entities = SecureChildShareWorld.EntitiesOver(() => _world);
        entities
            .Setup(e => e.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, string[] columns, CancellationToken _) => Task.FromResult(_world.Retrieve(table, id, columns)));
        var probe = SecureChildShareWorld.ColumnProbe();
        var coreAncestors = new CoreAncestorResolver(entities.Object, async (table, ct) =>
        {
            var columns = new HashSet<string>(await probe(table, ct), StringComparer.OrdinalIgnoreCase);
            if (recordColumn && table == "sprk_communication")
                columns.Add(AccessInheritance.Column);
            return columns;
        }, NullLogger<CoreAncestorResolver>.Instance);

        var service = new CommunicationService(
            CommunicationChannelTestFactory.CreateDispatcher(graph.Object),
            senderValidator,
            Mock.Of<ICommunicationDataverseService>(),
            entityService.Object,
            Mock.Of<IDocumentDataverseService>(),
            null!, // CommunicationAccountService — not reached by a shared-mailbox send without attachments
            null!, // JobSubmissionService — not reached
            Mock.Of<ICommunicationEnrichmentService>(),
            Options.Create(options),
            coreAncestors,
            new RecordOwnershipResolverDouble(),
            NullLogger<CommunicationService>.Instance);

        await service.SendAsync(new SendCommunicationRequest
        {
            To = ["recipient@example.com"],
            Subject = "#4311",
            Body = "<p>body</p>",
            BodyFormat = BodyFormat.HTML,
            CommunicationType = CommunicationType.Email,
            Associations = [new CommunicationAssociation { EntityType = "sprk_matter", EntityId = matter, EntityName = "Primary" }],
            CorrelationId = "issue-4311",
        });

        return written ?? throw new InvalidOperationException("The outbound sender wrote no sprk_communication row.");
    }

    private sealed class AcceptedHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Accepted));
    }
}
