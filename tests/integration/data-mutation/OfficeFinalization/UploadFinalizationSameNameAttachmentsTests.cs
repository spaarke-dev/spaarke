using System.Text.Json;
using System.Text.Json.Nodes;
using Azure.Core;
using Azure.Messaging.ServiceBus;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Models.Office;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Email;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Office;
using Sprk.Bff.Api.Tests.Auth.SpeAdmin;
using Sprk.Bff.Api.Tests.Infrastructure.Cache;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Sprk.Bff.Api.Workers.Office;
using Sprk.Bff.Api.Workers.Office.Messages;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.OfficeFinalization;

/// <summary>
/// spaarkeai-word-add-in-r1 task 145 (D1): an Outlook save of an email with two DIFFERENT attachments of the same name. The
/// worker stored every child at <c>{parentDocumentId:N}_{name}</c> through the path-keyed PUT that replaces silently, so the
/// second file overwrote the first, the second child's create was refused by <c>sprk_graphitemid_uk</c>, and the one document
/// left held the second file's bytes. Every ticked file must become its own document holding its own bytes.
/// </summary>
/// <remarks>
/// <para>The real worker through <see cref="UploadFinalizationWorker.ProcessAsync"/>, as task 138's suite, over a REAL
/// <c>.eml</c>: built by the save's own builder (<see cref="OfficeEmailEnricher.BuildEmlFromMetadata"/>) and parsed by the
/// worker's own converter (<see cref="EmailToEmlConverter"/>). SPE is a drive keyed by path that keeps the item id and replaces
/// the bytes on a second PUT (Graph's simple upload); the Dataverse double enforces <c>sprk_graphitemid_uk</c>.</para>
/// </remarks>
[Trait("status", "task-145-word-add-in-r1")]
public class UploadFinalizationSameNameAttachmentsTests
{
    internal const string SameName = "report.pdf";
    internal static readonly Guid EmlDocumentId = Guid.Parse("14514514-0145-4145-8145-00000000d0c0");
    internal static readonly byte[] First = Bytes(1);
    internal static readonly byte[] Second = Bytes(2);

    [Fact]
    public async Task FirstSave_BothSameNameAttachmentsTicked_CreatesTwoDocuments_EachHoldingItsOwnBytes()
    {
        var world = new World(Attachment("a1", SameName, First), Attachment("a2", SameName, Second));

        var outcome = await world.Worker.ProcessAsync(world.Message(world.Payload(new List<string> { SameName })), CancellationToken.None);

        outcome.IsSuccess.Should().BeTrue();
        world.Created.Should().HaveCount(2, "each ticked attachment becomes its own document");
        world.Children().Select(c => c.Name).Should().Equal(new[] { SameName, "report (2).pdf" },
            "task 146: the second document of a repeated name carries its stored file's \" (2)\"");
        world.Created.Select(c => world.Drive.BytesOf(c.FilePointer!.ItemId))
            .Should().BeEquivalentTo(new[] { First, Second }, o => o.WithStrictOrdering(), "each document reads back its own file");
    }

    [Fact]
    public async Task FirstSave_ANameThatOccursOnce_KeepsTodaysExactStoredPath()
    {
        var world = new World(Attachment("a1", SameName, First), Attachment("a2", "brief.pdf", Second));

        (await world.Worker.ProcessAsync(world.Message(world.Payload(selection: null)), CancellationToken.None)).IsSuccess.Should().BeTrue();

        world.Drive.Paths.Should().BeEquivalentTo($"{EmlDocumentId:N}_{SameName}", $"{EmlDocumentId:N}_brief.pdf");
    }

    [Fact]
    public async Task FirstSave_Retried_WritesTheSameStoredNames_AndNoThirdFileOrSecondDocument()
    {
        var world = new World(Attachment("a1", SameName, First), Attachment("a2", SameName, Second));
        var payload = world.Payload(new List<string> { SameName });

        (await world.Worker.ProcessAsync(world.Message(payload), CancellationToken.None)).IsSuccess.Should().BeTrue();
        var paths = world.Drive.Paths.ToList();
        // Delivered again as the first attempt: the creates are refused, and the retry that follows finds both saved.
        (await world.Worker.ProcessAsync(world.Message(payload), CancellationToken.None)).Retryable.Should().BeTrue();
        (await world.Worker.ProcessAsync(world.Message(payload) with { Attempt = 2 }, CancellationToken.None)).IsSuccess.Should().BeTrue();

        world.Drive.Paths.Should().BeEquivalentTo(paths, "a retry overwrites the same two items");
        paths.Should().BeEquivalentTo($"{EmlDocumentId:N}_{SameName}", $"{EmlDocumentId:N}_report (2).pdf");
        world.Created.Should().HaveCount(2, "the retry's creates are refused by sprk_graphitemid_uk: no orphan, no third document");
    }

    // ── Shared fixture (the D3 / D4 suites use it too) ─────────────────────────────────────────────────────────────

    internal static byte[] Bytes(byte seed) => Enumerable.Range(0, 30_000).Select(i => (byte)((i * 7 + seed) % 251)).ToArray();

    internal static AttachmentReference Attachment(string id, string name, byte[] bytes, string contentType = "application/pdf") => new()
    {
        AttachmentId = id,
        FileName = name,
        ContentType = contentType,
        Size = bytes.Length,
        ContentBase64 = Convert.ToBase64String(bytes),
    };

    /// <summary>The email of the save: its attachments are in the <c>.eml</c> the save's own builder writes.</summary>
    internal static EmailMetadata Email(IEnumerable<AttachmentReference> attachments) => new()
    {
        Subject = "Status",
        SenderEmail = "counsel@test.com",
        InternetMessageId = "<CAF0-145@mail.example.com>",
        Body = "<p>see attached</p>",
        IsBodyHtml = true,
        Attachments = attachments.ToList(),
    };

    /// <summary>An SPE drive keyed by path: a second PUT to a path replaces its bytes and keeps its item id, as Graph's does.</summary>
    internal sealed class PathKeyedDrive
    {
        private readonly object _gate = new();
        private readonly Dictionary<string, (string ItemId, byte[] Bytes)> _byPath = new(StringComparer.OrdinalIgnoreCase);

        public IReadOnlyCollection<string> Paths
        {
            get { lock (_gate) return _byPath.Keys.ToList(); }
        }

        public FileHandleDto Put(string path, Stream content)
        {
            using var ms = new MemoryStream();
            if (content.CanSeek)
                content.Position = 0;
            content.CopyTo(ms);
            lock (_gate)
            {
                var itemId = _byPath.TryGetValue(path, out var existing) ? existing.ItemId : $"item-{_byPath.Count + 1}";
                _byPath[path] = (itemId, ms.ToArray());
                return new FileHandleDto(itemId, path, null, ms.Length, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null, false, null);
            }
        }

        public byte[]? BytesOf(string? itemId)
        {
            lock (_gate) return _byPath.Values.Where(v => v.ItemId == itemId).Select(v => v.Bytes).FirstOrDefault();
        }

        public SpeDriveItemSummary? ItemAt(string path)
        {
            lock (_gate)
                return _byPath.TryGetValue(path, out var item)
                    ? new SpeDriveItemSummary(item.ItemId, path, item.Bytes.Length, null, null, null, null, null, null)
                    : null;
        }
    }

    internal sealed class World
    {
        private const string EmlItemId = "item-eml";
        private readonly object _gate = new();
        private readonly List<DocumentEntity> _documents = new();
        private readonly Dictionary<string, int> _createOrdinals = new(StringComparer.Ordinal);
        private readonly byte[] _eml;

        public World(params AttachmentReference[] attachments)
            : this(NullLogger<UploadFinalizationWorker>.Instance, attachments)
        {
        }

        /// <summary>Task 168: the same world, with the worker writing to <paramref name="logger"/>.</summary>
        public World(ILogger<UploadFinalizationWorker> logger, params AttachmentReference[] attachments)
        {
            EmailMetadata = Email(attachments);
            using (var eml = OfficeEmailEnricher.BuildEmlFromMetadata(EmailMetadata))
            using (var copy = new MemoryStream())
            {
                eml.CopyTo(copy);
                _eml = copy.ToArray();
            }

            var documents = new Mock<IDocumentDataverseService>();
            documents
                .Setup(d => d.CreateDocumentAsync(It.IsAny<CreateDocumentRequest>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((CreateDocumentRequest request, CancellationToken _) =>
                {
                    lock (_gate)
                    {
                        // sprk_graphitemid_uk: one document per drive item.
                        if (request.FilePointer is { } pointer && _documents.Any(d => d.GraphItemId == pointer.ItemId))
                            throw new InvalidOperationException("Test: a record with the same sprk_graphitemid already exists.");

                        var id = Guid.NewGuid().ToString();
                        _createOrdinals[id] = Created.Count;
                        Created.Add(request);
                        // As production: the create writes sprk_documentname only; sprk_filename comes in the update (task 146).
                        _documents.Add(new DocumentEntity
                        {
                            Id = id,
                            Name = request.Name,
                            FileName = null,
                            GraphDriveId = request.FilePointer?.DriveId,
                            GraphItemId = request.FilePointer?.ItemId,
                            ParentDocumentId = request.ParentDocumentLookup?.ToString(),
                        });
                        return id;
                    }
                });
            // Task 146: the worker writes sprk_filename (and the shown name) in the update after the create, so the double keeps
            // what the update wrote — or, for a create a test names in FailingUpdates, fails the update and keeps the create's row.
            documents
                .Setup(d => d.UpdateDocumentAsync(It.IsAny<string>(), It.IsAny<UpdateDocumentRequest>(), It.IsAny<CancellationToken>()))
                .Returns((string id, UpdateDocumentRequest update, CancellationToken _) =>
                {
                    lock (_gate)
                    {
                        if (_createOrdinals.TryGetValue(id, out var ordinal) && FailingUpdates.Contains(ordinal))
                            throw new InvalidOperationException("Test: the update after the create failed.");

                        if (_documents.FirstOrDefault(d => d.Id == id) is { } document)
                        {
                            if (update.Name is not null)
                                document.Name = update.Name;
                            if (update.FileName is not null)
                                document.FileName = update.FileName;
                        }
                    }

                    return Task.CompletedTask;
                });
            documents
                .Setup(d => d.GetDocumentsByParentAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((Guid parentId, CancellationToken _) =>
                {
                    lock (_gate)
                        return (IEnumerable<DocumentEntity>)_documents.Where(d => d.ParentDocumentId == parentId.ToString()).ToList();
                });

            var gcf = Mock.Of<IGraphClientFactory>();
            var spe = new Mock<SpeFileStore>(
                MockBehavior.Loose,
                new ContainerOperations(gcf, TestSpeOwnership.AllowAll(gcf), Mock.Of<ILogger<ContainerOperations>>()),
                new DriveItemOperations(gcf, TestSpeOwnership.AllowAll(gcf), Mock.Of<ILogger<DriveItemOperations>>()),
                new UploadSessionManager(gcf, TestSpeOwnership.AllowAll(gcf), Mock.Of<IHttpClientFactory>(), Mock.Of<ILogger<UploadSessionManager>>()),
                new UserOperations(gcf, Mock.Of<ILogger<UserOperations>>()),
                null!);
            spe.Setup(s => s.DownloadFileAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string _, string itemId, CancellationToken _) =>
                {
                    if (itemId == EmlItemId)
                        return new MemoryStream(_eml);
                    if (UnreadableItems.Contains(itemId))
                        throw new IOException("Test: SPE read failed.");
                    return Drive.BytesOf(itemId) is { } bytes ? new MemoryStream(bytes) : null;
                });
            spe.Setup(s => s.UploadSmallAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string _, string path, Stream content, CancellationToken _) => (FileHandleDto?)Drive.Put(path, content));
            spe.Setup(s => s.GetDriveItemByPathAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string _, string path, CancellationToken _) => Drive.ItemAt(path));
            Spe = spe;

            var converter = new EmailToEmlConverter(
                new HttpClient(),
                Options.Create(new EmailProcessingOptions()),
                new ConfigurationBuilder().Build(),
                Mock.Of<TokenCredential>(),
                NullLogger<EmailToEmlConverter>.Instance);

            var services = new ServiceCollection();
            services.AddScoped(_ => spe.Object);
            services.AddScoped<IEmailToEmlConverter>(_ => converter);
            services.AddScoped(_ => new AttachmentFilterService(
                Options.Create(new EmailProcessingOptions()), NullLogger<AttachmentFilterService>.Instance));
            services.AddScoped(_ => new OfficeStorageUploader(spe.Object, NullLogger<OfficeStorageUploader>.Instance));
            // The real pointer check (round 72 rule) over a world in which every drive is a business unit's container and
            // every row and item has one creator: a pointer is allowed unless a test marks its item otherwise (Pointers.Items).
            Pointers.AddOrdinaryRecord("matter", PickedMatter);
            var resolver = Pointers.Build();
            services.AddScoped(_ => resolver);
            services.AddSingleton(Pointers.EntityService!);
            // #4848: the .eml row as the save left it (Payload), which a retry reads again.
            var row = TestRecordContainerResolver.DocumentPointerWorld.Document(EmlDocumentId);
            row["ownerid"] = new Microsoft.Xrm.Sdk.EntityReference("team", RecordOwnershipResolverDouble.DefaultTeamId);
            row["sprk_matter"] = new Microsoft.Xrm.Sdk.EntityReference("sprk_matter", PickedMatter);
            row["sprk_relatedcommunication"] = new Microsoft.Xrm.Sdk.EntityReference("sprk_communication", SavedCommunication);
            Pointers.Rows[("sprk_document", EmlDocumentId)] = row;
            Pointers.Rows[("sprk_communication", SavedCommunication)] = new Microsoft.Xrm.Sdk.Entity("sprk_communication", SavedCommunication)
            {
                ["owningbusinessunit"] = new Microsoft.Xrm.Sdk.EntityReference(
                    "businessunit", row.GetAttributeValue<Microsoft.Xrm.Sdk.EntityReference>("owningbusinessunit").Id),
            };
            services.AddScoped(_ => Indexing.Object);
            var provider = services.BuildServiceProvider();

            var jobSubmission = new Mock<JobSubmissionService>(
                MockBehavior.Loose,
                Options.Create(new ServiceBusOptions()),
                NullLogger<JobSubmissionService>.Instance,
                new Mock<ServiceBusClient>().Object);
            jobSubmission
                .Setup(j => j.SubmitJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);

            // Review fixes (task 145): the job row's stage and status, as the add's outcome tests read them.
            var jobs = new Mock<IProcessingJobService>();
            jobs.Setup(p => p.UpdateProcessingJobAsync(It.IsAny<Guid>(), It.IsAny<object>(), It.IsAny<CancellationToken>()))
                .Callback((Guid _, object update, CancellationToken _) =>
                {
                    var type = update.GetType();
                    lock (_gate)
                        JobUpdates.Add((
                            type.GetProperty("Status")?.GetValue(update) as int?,
                            type.GetProperty("CurrentStage")?.GetValue(update) as string,
                            type.GetProperty("ErrorMessage")?.GetValue(update) as string));
                })
                .Returns(Task.CompletedTask);
            Documents = documents;
            Jobs = jobs;
            Submissions = jobSubmission;

            Worker = new UploadFinalizationWorker(
                logger,
                new InMemoryTenantCache(),
                ServiceBus.Object,
                provider.GetRequiredService<IServiceScopeFactory>(),
                Options.Create(new ServiceBusOptions()),
                Options.Create(new GraphOptions()),
                documents.Object,
                jobs.Object,
                jobSubmission.Object,
                new ConfigurationBuilder().Build(),
                OwnerTeams);
        }

        public EmailMetadata EmailMetadata { get; }

        public UploadFinalizationWorker Worker { get; }

        public Mock<SpeFileStore> Spe { get; }

        /// <summary>The Dataverse document double (a test may make a create fail).</summary>
        public Mock<IDocumentDataverseService> Documents { get; }

        /// <summary>Task 172: the job service (the email artifact is created through it) and the queue of the follow-on jobs.</summary>
        public Mock<IProcessingJobService> Jobs { get; }

        public Mock<JobSubmissionService> Submissions { get; }

        /// <summary>#4916: the client the worker sends its own retry with.</summary>
        public Mock<ServiceBusClient> ServiceBus { get; } = new();

        /// <summary>#4916: the index job's enqueue; queues by default.</summary>
        public Mock<IPostUploadIndexingEnqueuer> Indexing { get; } = new();

        /// <summary>#4848: who owns the children of a payload without a carried team (a null team: nobody).</summary>
        public RecordOwnershipResolverDouble OwnerTeams { get; } = new();

        /// <summary>Every job row update the worker wrote: status, stage, error message.</summary>
        public List<(int? Status, string? Stage, string? ErrorMessage)> JobUpdates { get; } = new();

        public PathKeyedDrive Drive { get; } = new();

        /// <summary>The ordinary matter the messages are filed to; an add asks it again right before it stores (task 172).</summary>
        internal static readonly Guid PickedMatter = Guid.Parse("14514514-0145-4145-8145-0000000000aa");

        internal static readonly Guid SavedCommunication = Guid.Parse("14514514-0145-4145-8145-00000000c0c0");

        /// <summary>The facts the document-pointer check reads (every container is the root business unit's).</summary>
        public TestRecordContainerResolver.DocumentPointerWorld Pointers { get; } = new() { RootClaims = _ => true };

        public List<CreateDocumentRequest> Created { get; } = new();

        /// <summary>Task 146: the creates (0-based, in <see cref="Created"/> order) whose follow-up update fails.</summary>
        public HashSet<int> FailingUpdates { get; } = new();

        /// <summary>Task 146: the children of the <c>.eml</c> as Dataverse holds them now (names after the updates).</summary>
        public List<DocumentEntity> Children()
        {
            lock (_gate)
                return _documents.Where(d => d.ParentDocumentId == EmlDocumentId.ToString()).ToList();
        }

        /// <summary>Items whose content read faults (the D4 read-fault direction).</summary>
        public HashSet<string> UnreadableItems { get; } = new();

        public byte[] EmlBytes => _eml;

        /// <summary>A child stored under the PRE-task-145 rule: <c>{eml:N}_{name}</c>, holding <paramref name="bytes"/>.</summary>
        public void SeedOldRuleChild(string name, byte[] bytes)
        {
            var handle = Drive.Put($"{EmlDocumentId:N}_{SpeUploadPath.SanitizeFileName(name)}", new MemoryStream(bytes));
            lock (_gate)
                _documents.Add(new DocumentEntity
                {
                    Id = Guid.NewGuid().ToString(),
                    Name = name,
                    FileName = name,
                    GraphDriveId = "b!drive",
                    GraphItemId = handle.Id,
                    ParentDocumentId = EmlDocumentId.ToString(),
                });
        }

        /// <summary>The payload of the save: today's names, plus (task 145) the selection the save resolved, when given.</summary>
        public JsonElement Payload(
            List<string>? selection,
            bool attachmentsOnly = false,
            List<SelectedAttachmentPayload>? selectedAttachments = null)
        {
            var payload = new UploadFinalizationPayload
            {
                ContentType = SaveContentType.Email,
                AssociationType = "matter",
                AssociationId = PickedMatter,
                ContainerId = "b!drive",
                TempFileLocation = $"spe://b!drive/{EmlItemId}",
                FileName = "Status.eml",
                FileSize = _eml.Length,
                DocumentId = EmlDocumentId,
                OwningTeamId = RecordOwnershipResolverDouble.DefaultTeamId,
                TriggerAiProcessing = false,
                RelatedCommunicationId = SavedCommunication,
                EmailMetadata = new EmailArtifactPayload
                {
                    Subject = "Status",
                    SenderEmail = "counsel@test.com",
                    InternetMessageId = "<CAF0-145@mail.example.com>",
                    HasAttachments = true,
                    SelectedAttachmentFileNames = selection,
                    SelectedAttachments = selectedAttachments,
                },
            };

            var node = JsonSerializer.SerializeToNode(payload)!.AsObject();
            if (attachmentsOnly)
                node["AttachmentsOnly"] = true;
            return JsonSerializer.SerializeToElement(node);
        }

        public OfficeJobMessage Message(JsonElement payload) => new()
        {
            JobId = Guid.NewGuid(),
            JobType = OfficeJobType.UploadFinalization,
            CorrelationId = "corr-145",
            IdempotencyKey = $"idem-145-{Guid.NewGuid():N}",
            UserId = "5a5a5a5a-0000-4000-8000-00000000cafe",
            Attempt = 1,
            MaxAttempts = 3,
            Payload = payload,
        };
    }
}
