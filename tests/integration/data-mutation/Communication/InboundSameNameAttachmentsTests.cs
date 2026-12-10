using FluentAssertions;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Graph.Models;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Email;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Tests.Services.Communication;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using DataverseEntity = Microsoft.Xrm.Sdk.Entity;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Communication;

/// <summary>
/// spaarkeai-word-add-in-r1 task 145 (D2): a mailbox-captured email with two DIFFERENT attachments of the same name. The
/// inbound upload stored every attachment at <c>{communicationId:N}_{name}</c> through the path-keyed PUT that replaces
/// silently, so the second file overwrote the first and both documents pointed at one item holding the second file's
/// bytes. Each document must read back its own bytes; a name that occurs once keeps today's exact path.
/// </summary>
/// <remarks>
/// The real <see cref="IncomingCommunicationProcessor"/> attachment loop, doubled only at its module boundaries: the SPE
/// facade (a drive keyed by path that replaces on a second PUT, as Graph does), the Dataverse writes, and the noise filter.
/// </remarks>
[Trait("status", "task-145-word-add-in-r1")]
public partial class InboundSameNameAttachmentsTests
{
    private const string ArchiveDrive = "b!archive";
    private static readonly Guid CommunicationId = Guid.Parse("14514514-0145-4145-8145-00000000c0c0");

    [Fact]
    public async Task TwoDifferentAttachmentsWithTheSameName_AreStoredAsTwoFiles_EachDocumentHoldingItsOwnBytes()
    {
        var world = new World();
        var first = Bytes(1);
        var second = Bytes(2);

        await world.Processor.ProcessIncomingAttachmentsAsync(
            new List<Attachment> { File("report.pdf", first), File("report.pdf", second) },
            "intake@contoso.com", "graph-msg-145", CommunicationId,
            Sprk.Bff.Api.Services.Dataverse.RecordOwnerResolution.Owned(RecordOwnershipResolverDouble.DefaultTeamId),
            CancellationToken.None);

        var documents = world.Documents();
        documents.Should().HaveCount(2, "each attachment is its own document");
        documents.Select(d => (string)d["sprk_documentname"]).Should().Equal(new[] { "report.pdf", "report (2).pdf" },
            "task 146: the second document of a repeated name carries its stored file's \" (2)\"");
        documents.Select(d => world.Drive.BytesOf((string)d["sprk_graphitemid"]))
            .Should().BeEquivalentTo(new[] { first, second }, o => o.WithStrictOrdering(), "each document reads back its own file");
    }

    [Fact]
    public async Task ANameThatOccursOnce_KeepsTodaysExactStoredPath()
    {
        var world = new World();

        await world.Processor.ProcessIncomingAttachmentsAsync(
            new List<Attachment> { File("report.pdf", Bytes(1)), File("brief.pdf", Bytes(2)) },
            "intake@contoso.com", "graph-msg-145", CommunicationId,
            Sprk.Bff.Api.Services.Dataverse.RecordOwnerResolution.Owned(RecordOwnershipResolverDouble.DefaultTeamId),
            CancellationToken.None);

        world.Drive.Paths.Should().BeEquivalentTo($"{CommunicationId:N}_report.pdf", $"{CommunicationId:N}_brief.pdf");
    }

    [Fact]
    public async Task ARetryOfTheSameMessage_WritesTheSameStoredNames_AndNoThirdFile()
    {
        var world = new World();
        var attachments = new List<Attachment> { File("report.pdf", Bytes(1)), File("report.pdf", Bytes(2)) };
        var owner = Sprk.Bff.Api.Services.Dataverse.RecordOwnerResolution.Owned(RecordOwnershipResolverDouble.DefaultTeamId);

        await world.Processor.ProcessIncomingAttachmentsAsync(attachments, "intake@contoso.com", "graph-msg-145", CommunicationId, owner, CancellationToken.None);
        var firstRun = world.Drive.Paths.ToList();
        await world.Processor.ProcessIncomingAttachmentsAsync(attachments, "intake@contoso.com", "graph-msg-145", CommunicationId, owner, CancellationToken.None);

        world.Drive.Paths.Should().BeEquivalentTo(firstRun, "a retry overwrites the same two items rather than adding a third");
        firstRun.Should().BeEquivalentTo($"{CommunicationId:N}_report.pdf", $"{CommunicationId:N}_report (2).pdf");
    }

    // ── Helpers ────────────────────────────────────────────────────────────────────────────────────────────────────

    private static byte[] Bytes(byte seed) => Enumerable.Range(0, 30_000).Select(i => (byte)((i * 7 + seed) % 251)).ToArray();

    private static FileAttachment File(string name, byte[] bytes) => new()
    {
        Name = name,
        ContentType = "application/pdf",
        ContentBytes = bytes,
    };

    /// <summary>An SPE drive keyed by path: a second PUT to a path replaces it and keeps the item id, as Graph's does.</summary>
    internal sealed class PathKeyedDrive
    {
        private readonly Dictionary<string, (string ItemId, byte[] Bytes)> _byPath = new(StringComparer.OrdinalIgnoreCase);

        public IReadOnlyCollection<string> Paths => _byPath.Keys;

        public FileHandleDto Put(string path, Stream content)
        {
            using var ms = new MemoryStream();
            if (content.CanSeek)
                content.Position = 0;
            content.CopyTo(ms);
            var itemId = _byPath.TryGetValue(path, out var existing) ? existing.ItemId : $"item-{_byPath.Count + 1}";
            _byPath[path] = (itemId, ms.ToArray());
            return new FileHandleDto(itemId, path, null, ms.Length, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null, false, null);
        }

        public byte[]? BytesOf(string itemId) => _byPath.Values.Where(v => v.ItemId == itemId).Select(v => v.Bytes).FirstOrDefault();
    }

    private sealed class World
    {
        private readonly List<DataverseEntity> _created = new();

        public World()
        {
            var gcf = Mock.Of<IGraphClientFactory>();
            var spe = new Mock<SpeFileStore>(
                MockBehavior.Loose,
                new ContainerOperations(gcf, TestSpeOwnership.AllowAll(gcf), Mock.Of<ILogger<ContainerOperations>>()),
                new DriveItemOperations(gcf, TestSpeOwnership.AllowAll(gcf), Mock.Of<ILogger<DriveItemOperations>>()),
                new UploadSessionManager(gcf, TestSpeOwnership.AllowAll(gcf), Mock.Of<IHttpClientFactory>(), Mock.Of<ILogger<UploadSessionManager>>()),
                new UserOperations(gcf, Mock.Of<ILogger<UserOperations>>()),
                null!);
            spe.Setup(s => s.UploadSmallAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string _, string path, Stream content, CancellationToken _) => (FileHandleDto?)Drive.Put(path, content));

            var filter = new Mock<IEmailAttachmentProcessor>();
            filter.Setup(f => f.ShouldFilterAttachment(It.IsAny<string>(), It.IsAny<long>(), It.IsAny<string>())).Returns(false);

            var services = new ServiceCollection();
            services.AddScoped(_ => spe.Object);
            services.AddScoped(_ => filter.Object);
            services.AddScoped(_ => NonSecureContainerResolver());
            services.AddScoped(_ => Mock.Of<IPostUploadIndexingEnqueuer>());
            // Task 158 round 4b: the document create runs through the create-time filing helper, which the host composes with the
            // (singleton) CoreAncestorResolver; this loop's communication is no Resolved email, so nothing of its filing is written.
            services.AddSingleton(_ => CoreAncestorResolverFixtures.Inert());
            var provider = services.BuildServiceProvider();

            var dv = new Mock<IDataverseService>();
            dv.Setup(d => d.CreateAsync(It.IsAny<DataverseEntity>(), It.IsAny<CancellationToken>()))
                .Callback<DataverseEntity, CancellationToken>((e, _) => _created.Add(e))
                .ReturnsAsync(() => Guid.NewGuid());

            var jobSubmission = new Mock<JobSubmissionService>(
                MockBehavior.Loose,
                Options.Create(new ServiceBusOptions()),
                Mock.Of<ILogger<JobSubmissionService>>(),
                new Mock<Azure.Messaging.ServiceBus.ServiceBusClient>().Object).Object;
            var accountService = new CommunicationAccountService(
                dv.Object, dv.Object, Mock.Of<IDistributedCache>(), Mock.Of<ILogger<CommunicationAccountService>>());

            Processor = new IncomingCommunicationProcessor(
                gcf,
                dv.Object,
                dv.Object,
                accountService,
                new IncomingAssociationResolver(
                    Array.Empty<IAssociationRung>(),
                    dv.Object, dv.Object,
                    AssociationTestSupport.Mapper(),
                    CoreAncestorResolverFixtures.Inert(),
                    new RecordOwnershipResolverDouble(),
                    NullLogger<IncomingAssociationResolver>.Instance),
                new GraphMessageNormalizer(),
                new GraphMessageToEmlConverter(),
                provider.GetRequiredService<IServiceScopeFactory>(),
                jobSubmission,
                new NotificationService(Mock.Of<IGenericEntityService>(), Mock.Of<ILogger<NotificationService>>()),
                Mock.Of<ICommunicationEnrichmentService>(),
                Options.Create(new CommunicationOptions { ArchiveContainerId = ArchiveDrive }),
                Mock.Of<ITextExtractor>(),
                Options.Create(new AttachmentMatchOptions { Enabled = false }),
                new ConfigurationBuilder().Build(),
                new RecordOwnershipResolverDouble(),
                NullLogger<IncomingCommunicationProcessor>.Instance);
        }

        public IncomingCommunicationProcessor Processor { get; }

        public PathKeyedDrive Drive { get; } = new();

        public List<DataverseEntity> Documents() => _created.Where(e => e.LogicalName == "sprk_document").ToList();

        /// <summary>Task 146: every row the loop created of <paramref name="logicalName"/>, in order.</summary>
        public List<DataverseEntity> Rows(string logicalName) => _created.Where(e => e.LogicalName == logicalName).ToList();

        /// <summary>A real resolver answering "regards nothing secure" (as <c>SpeFlatUploadPathTests</c>), so the archive container is used.</summary>
        private static CommunicationContainerResolver NonSecureContainerResolver()
        {
            var securable = new HashSet<string>(StringComparer.Ordinal) { "sprk_matter" };
            var securableEntities = new Mock<ISecurableEntityRegistry>();
            securableEntities.Setup(r => r.GetSecurableEntitiesAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "sprk_matter" });
            securableEntities.Setup(r => r.GetSecurableContainerOwnersAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "sprk_matter" });
            securableEntities.Setup(r => r.ClassifyEntityAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string name, CancellationToken _) => TestEntityCatalog.Classify(
                    name, securable, new HashSet<string>(StringComparer.Ordinal) { "sprk_matter", "sprk_communication" }));

            var resolverEntities = new Mock<IGenericEntityService>();
            resolverEntities.Setup(s => s.RetrieveAsync("sprk_communication", CommunicationId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new DataverseEntity("sprk_communication") { Id = CommunicationId });

            return new CommunicationContainerResolver(
                new RecordContainerResolver(securableEntities.Object, resolverEntities.Object, Mock.Of<ILogger<RecordContainerResolver>>()),
                securableEntities.Object,
                Mock.Of<ILogger<CommunicationContainerResolver>>());
        }
    }
}
