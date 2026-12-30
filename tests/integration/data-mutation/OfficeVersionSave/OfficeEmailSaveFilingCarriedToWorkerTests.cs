// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/OfficeVersionSave/**`
//   - Justification: spaarkeai-word-add-in-r1 task 155c (#3879) — the filing an Outlook email save decided for its .eml under the
//     communication C (task 155b-2) is carried to the upload-finalization worker on the job payload, and the documents the worker
//     creates for that save (each attachment child, and the fallback create of the .eml) take exactly that filing; a message queued
//     before the change behaves as before. Closed test set: projects/spaarkeai-word-add-in-r1/notes/155-briefs/brief155c.md
//     (tests 1-5; tests 6 and 7 dropped by the re-run decision).

using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Azure.Messaging.ServiceBus;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Email;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Tests.AccessControl;
using Sprk.Bff.Api.Tests.Auth.SpeAdmin;
using Sprk.Bff.Api.Tests.DataMutation.ExternalAccess;
using Sprk.Bff.Api.Tests.Infrastructure.Cache;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Sprk.Bff.Api.Workers.Office;
using Sprk.Bff.Api.Workers.Office.Messages;
using Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;
using Xunit;
using SaveContentType = Sprk.Bff.Api.Models.Office.SaveContentType;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.OfficeVersionSave;

/// <summary>
/// Task 155c: an Office email save over the shared host (<see cref="EmailFilingSaveHost"/>, the REAL route, <c>OfficeService</c> and
/// create-time helper), then the finalization message it queued run by the REAL <see cref="UploadFinalizationWorker"/>
/// (<see cref="CarriedFilingWorker"/>, doubled at its module boundaries only, as the task 130 worker tests do). The message is the
/// save's own JSON, changed only where the scenario needs it (the email's attachments; no document id for the fallback create).
/// </summary>
[Trait("status", "task-155c-word-add-in-r1")]
public sealed class OfficeEmailSaveFilingCarriedToWorkerTests
    : SharedHostTest<OfficeVersionSaveEmailFilingHost>, IClassFixture<OfficeVersionSaveEmailFilingHost>
{
    public OfficeEmailSaveFilingCarriedToWorkerTests(OfficeVersionSaveEmailFilingHost fixture)
        : base(fixture)
    {
    }

    private const string MirrorCategory = "Sprk.Bff.Api.Services.Communication.EmailDocumentFilingMirror";

    // ── 1. C Resolved to X, pick Y, two attachments ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task ResolvedToX_PickY_EachAttachmentChildCarriesX_DirectAndRelated_XsOwner_ThePlansAccess_LinkedToC_UnderTheEml()
    {
        using var host = EmailFilingSaveHost.ResolvedToX(Fixture);
        host.KnownNonSecurableTables.Add("sprk_communication"); // a real table, as production classifies it
        host.World.RecordNames[("sprk_event", EmailFilingSaveHost.XEvent)] = "Hearing (155c)"; // the event has a row, as in Dataverse
        var response = await host.SaveAsync();
        response.StatusCode.Should().Be(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        var eml = host.World.CreatedDocumentRequests.Should().ContainSingle().Subject;

        var (payload, emlId) = SavedPayload(host, withAttachments: true);
        using var scope = host.Services.CreateScope(); // #4868: X's own rows, which the worker asks before it stores
        var worker = new CarriedFilingWorker(
            id => host.World.EmailFiling.CommunicationRow(id), scope.ServiceProvider.GetRequiredService<Sprk.Bff.Api.Infrastructure.Dataverse.RecordContainerResolver>());
        (await worker.Worker.ProcessAsync(CarriedFilingWorker.Message(payload), CancellationToken.None)).IsSuccess.Should().BeTrue();

        worker.Created.Should().HaveCount(2, "both attachments become child documents");
        foreach (var (child, childId) in worker.Created)
        {
            child.Association.Should().NotBeNull();
            child.Association!.Field.LogicalName.Should().Be("sprk_project", "X's primary goes to its direct column, as on the .eml");
            child.Association.RecordId.Should().Be(EmailFilingSaveHost.X, "the .eml's filing, never the pick");
            child.RelatedFiling.Should().ContainSingle().Which.Should().Be(
                new DocumentAssociationBind(EmailDocumentFilingMap.RelatedFieldFor("sprk_event")!, EmailFilingSaveHost.XEvent));
            child.OwningTeamId.Should().Be(EmailFilingSaveHost.XTeam, "X's owner, as the .eml's");
            child.AccessPermission.Should().Be(EmailFilingSaveHost.Standard, "the plan's Access Permission");
            child.AccessInheritanceRecord.Should().Be(eml.AccessInheritanceRecord, "the same record as the .eml's, in the create");
            child.RelatedCommunicationId.Should().Be(host.CommunicationId, "each child stays linked to C");
            child.ParentDocumentLookup.Should().Be(emlId, "each child keeps its parent .eml");
            child.ContainerId.Should().Be(EmailFilingSaveHost.XContainer, "the .eml's container, X's");

            // The create helper's after-create steps ran for the child, against C as the save planned it: C read once more, no
            // re-file seen (so no retry marker), and the sharee mirror step reached (none is composed in this worker).
            worker.MirrorLogs.Lines.Should().Contain(l =>
                l.Category == MirrorCategory && l.Level == LogLevel.Warning
                && l.Message.Contains(childId.ToString()) && l.Message.Contains("no secure sharee mirror is composed"));
        }

        worker.CommunicationReads.Should().HaveCount(2, "one look at C after each child's create").And.OnlyContain(id => id == host.CommunicationId);
        worker.MarkerWrites.Should().BeEmpty("C was not re-filed since the save planned it");
        worker.MirrorLogs.Lines.Should().NotContain(l => l.Category == MirrorCategory && l.Message.Contains("re-filed"),
            "the carried C as planned compares equal to C as read after each create");
    }

    // ── 2. D3: an existing C Suggested to Z, pick Y ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task D3_AnExistingCSuggestedToZ_PickY_TheChildrenAreOnY_WithTheDecidedAccessValue()
    {
        using var host = new EmailFilingSaveHost(Fixture, existing: true);
        host.World.EmailFiling.SeedCommunication(
            host.CommunicationId, AssociationStatusCodes.Suggested, primary: new EntityReference("sprk_matter", Guid.NewGuid()));
        var response = await host.SaveAsync();
        response.StatusCode.Should().Be(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        var eml = host.World.CreatedDocumentRequests.Should().ContainSingle().Subject;

        var (payload, emlId) = SavedPayload(host, withAttachments: true);
        var worker = new CarriedFilingWorker(
            id => host.World.EmailFiling.CommunicationRow(id), CarriedFilingWorker.ContainersForThePickOf(payload));
        (await worker.Worker.ProcessAsync(CarriedFilingWorker.Message(payload), CancellationToken.None)).IsSuccess.Should().BeTrue();

        worker.Created.Should().HaveCount(2);
        foreach (var (child, _) in worker.Created)
        {
            child.Association!.Field.LogicalName.Should().Be("sprk_matter");
            child.Association.RecordId.Should().Be(EmailFilingSaveHost.Y, "owner D3: the user's pick, as the .eml");
            child.RelatedFiling.Should().BeNull("nothing of C's unconfirmed filing is copied");
            child.AccessPermission.Should().Be(EmailFilingSaveHost.Standard, "the Access Permission decided for the .eml (M6)");
            child.AccessInheritanceRecord.Should().NotBeNullOrEmpty().And.Be(eml.AccessInheritanceRecord);
            child.RelatedCommunicationId.Should().Be(host.CommunicationId);
            child.ParentDocumentLookup.Should().Be(emlId);
        }

        worker.CommunicationReads.Should().BeEmpty("the after-create steps run only for a filed decision");
    }

    // ── 3. D3 with an undecided Access Permission ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task D3_AnUndecidedAccessPermission_TheChildrenAreRestricted_WithTheProvisionalMarker_AndLinkedToC_AsTheEml()
    {
        using var host = new EmailFilingSaveHost(Fixture, existing: true);
        host.World.EmailFiling.FaultParentRead("sprk_matter", EmailFilingSaveHost.Y);
        var response = await host.SaveAsync();
        response.StatusCode.Should().Be(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        host.World.CreatedDocumentRequests.Should().ContainSingle().Which.AccessPermission.Should().Be(EmailFilingSaveHost.Restricted);

        var (payload, emlId) = SavedPayload(host, withAttachments: true);
        var worker = new CarriedFilingWorker(
            id => host.World.EmailFiling.CommunicationRow(id), CarriedFilingWorker.ContainersForThePickOf(payload));
        (await worker.Worker.ProcessAsync(CarriedFilingWorker.Message(payload), CancellationToken.None)).IsSuccess.Should().BeTrue();

        worker.Created.Should().HaveCount(2);
        foreach (var (child, _) in worker.Created)
        {
            child.AccessPermission.Should().Be(EmailFilingSaveHost.Restricted, "fail closed, as the .eml");
            var (record, unreadable) = AccessInheritance.Parse(child.AccessInheritanceRecord);
            unreadable.Should().BeFalse();
            record!.OwnPermission.Should().Be(EmailFilingSaveHost.Restricted);
            record.OwnProvisional.Should().BeTrue("the provisional marker, set by the one setter, so the reconciler releases it");
            child.RelatedCommunicationId.Should().Be(host.CommunicationId, "linked to C in the same create");
            child.Association!.RecordId.Should().Be(EmailFilingSaveHost.Y);
            child.ParentDocumentLookup.Should().Be(emlId);
        }
    }

    // ── 4. A message queued before the change: no decision fields ────────────────────────────────────────────────

    [Fact]
    public async Task AMessageWithNoDecisionFields_QueuedBeforeTheChange_TheChildrenAreCreatedAsToday()
    {
        var communicationId = Guid.NewGuid();
        var pick = Guid.NewGuid();
        var emlId = Guid.NewGuid();

        // The message as a save before task 155c wrote it: the decision fields simply are not there.
        var payload = JsonSerializer.SerializeToElement(new UploadFinalizationPayload
        {
            ContentType = SaveContentType.Email,
            AssociationType = "matter",
            AssociationId = pick,
            ContainerId = "b!drive",
            TempFileLocation = "spe://b!drive/item-eml",
            FileName = "Status.eml",
            FileSize = 2048,
            DocumentId = emlId,
            OwningTeamId = RecordOwnershipResolverDouble.DefaultTeamId,
            TriggerAiProcessing = false,
            RelatedCommunicationId = communicationId,
            EmailMetadata = new EmailArtifactPayload { Subject = "Status", SenderEmail = "counsel@test.com", HasAttachments = true },
        });
        payload.EnumerateObject().Select(p => p.Name).Should().NotContain(n => n.Contains("Filing", StringComparison.OrdinalIgnoreCase),
            "an old message carries no filing decision");
        var worker = new CarriedFilingWorker(_ => null, CarriedFilingWorker.ContainersForThePickOf(payload));

        (await worker.Worker.ProcessAsync(CarriedFilingWorker.Message(payload), CancellationToken.None)).IsSuccess.Should().BeTrue();

        worker.Created.Should().HaveCount(2);
        foreach (var (child, _) in worker.Created)
        {
            child.Association!.Field.LogicalName.Should().Be("sprk_matter");
            child.Association.RecordId.Should().Be(pick, "the payload's association, as today");
            child.RelatedFiling.Should().BeNull();
            child.RelatedCommunicationId.Should().Be(communicationId);
            child.AccessPermission.Should().BeNull("as today: linked, and no Access Permission written");
            child.AccessInheritanceRecord.Should().BeNull();
            child.OwningTeamId.Should().Be(RecordOwnershipResolverDouble.DefaultTeamId);
            child.ParentDocumentLookup.Should().Be(emlId);
        }

        worker.CommunicationReads.Should().BeEmpty();
    }

    // ── 5. The worker's fallback create with a carried Filed decision ────────────────────────────────────────────

    [Fact]
    public async Task TheFallbackCreate_WithACarriedFiledDecision_TheEmlCarriesX_DirectAndRelated_WithThePlansAccess()
    {
        using var host = EmailFilingSaveHost.ResolvedToX(Fixture);
        var response = await host.SaveAsync();
        response.StatusCode.Should().Be(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        var saved = host.World.CreatedDocumentRequests.Should().ContainSingle().Subject;
        var worker = new CarriedFilingWorker(id => host.World.EmailFiling.CommunicationRow(id));

        var (payload, _) = SavedPayload(host, withAttachments: false, withoutDocumentId: true);
        (await worker.Worker.ProcessAsync(CarriedFilingWorker.Message(payload), CancellationToken.None)).IsSuccess.Should().BeTrue();

        var (eml, emlId) = worker.Created.Should().ContainSingle("the worker creates the save's .eml itself").Subject;
        eml.Association!.Field.LogicalName.Should().Be("sprk_project");
        eml.Association.RecordId.Should().Be(EmailFilingSaveHost.X, "the carried filing, never the pick");
        eml.RelatedFiling.Should().ContainSingle().Which.Should().Be(
            new DocumentAssociationBind(EmailDocumentFilingMap.RelatedFieldFor("sprk_event")!, EmailFilingSaveHost.XEvent));
        eml.RelatedCommunicationId.Should().Be(host.CommunicationId);
        eml.OwningTeamId.Should().Be(EmailFilingSaveHost.XTeam);
        eml.AccessPermission.Should().Be(EmailFilingSaveHost.Standard);
        eml.AccessInheritanceRecord.Should().Be(saved.AccessInheritanceRecord);
        worker.MirrorLogs.Lines.Should().Contain(l =>
            l.Category == MirrorCategory && l.Message.Contains(emlId.ToString()) && l.Message.Contains("no secure sharee mirror is composed"),
            "the create helper's after-create steps ran for the .eml the worker created");
        worker.CommunicationReads.Should().ContainSingle().Which.Should().Be(host.CommunicationId);
    }

    // ── Helpers ────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The finalization payload the save queued, as JSON, with the email marked as having attachments (the host's request names
    /// none) or its document id removed (the worker then creates the .eml itself). Nothing else is changed.
    /// </summary>
    private static (JsonElement Payload, Guid EmlId) SavedPayload(EmailFilingSaveHost host, bool withAttachments, bool withoutDocumentId = false)
    {
        var queued = host.World.FinalizationPayloads.Should().ContainSingle("the save queued one finalization message").Subject;
        var node = JsonNode.Parse(queued.GetRawText())!.AsObject();
        var emlId = node["DocumentId"]!.GetValue<Guid>();
        node["EmailMetadata"]!["HasAttachments"] = withAttachments;
        node["TriggerAiProcessing"] = false;
        if (withoutDocumentId)
            node.Remove("DocumentId");
        return (JsonSerializer.SerializeToElement(node), emlId);
    }
}

/// <summary>
/// The REAL <see cref="UploadFinalizationWorker"/> doubled at its module boundaries (Dataverse document and job services, SPE, the
/// .eml converter, the job and indexing queues), as <c>UploadFinalizationEmailCommunicationLinkTests</c> composes it, plus the REAL
/// <see cref="EmailDocumentFilingMirror"/> in its scope (task 155c: the create helper's after-create steps), over an app-only service
/// that answers C as <c>communication</c> gives it and records each read of C and each retry-marker write. No secure sharee
/// synchronizer is composed, so a filed create's sharee step logs its Warning (with the document id) instead.
/// </summary>
internal sealed class CarriedFilingWorker
{
    /// <summary>Task 172: the plain double with the ordinary record <paramref name="payload"/> is filed to, which every store of its attachments asks again.</summary>
    public static Sprk.Bff.Api.Infrastructure.Dataverse.RecordContainerResolver ContainersForThePickOf(JsonElement payload)
    {
        var message = payload.Deserialize<UploadFinalizationPayload>(new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        return TestRecordContainerResolver.ForOfficeAddFiledTo(message.AssociationType, message.AssociationId);
    }

    /// <param name="containers">Task 171: the container resolver the worker asks right before it stores; null = the plain double.</param>
    public CarriedFilingWorker(
        Func<Guid, Entity?> communication, Sprk.Bff.Api.Infrastructure.Dataverse.RecordContainerResolver? containers = null)
    {
        var documents = new Mock<IDocumentDataverseService>();
        documents
            .Setup(d => d.CreateDocumentAsync(It.IsAny<CreateDocumentRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((CreateDocumentRequest request, CancellationToken _) =>
            {
                var id = Guid.NewGuid();
                lock (Created)
                    Created.Add((request, id));
                return id.ToString();
            });
        // Task 155e (F3): an attachments-only message reads the .eml's children before and after its creates; they are the
        // documents this worker created under it.
        documents
            .Setup(d => d.GetDocumentsByParentAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid parent, CancellationToken _) =>
            {
                lock (Created)
                {
                    return Created
                        .Where(c => c.Request.ParentDocumentLookup == parent)
                        .Select(c => new DocumentEntity { Id = c.Id.ToString("D"), Name = c.Request.Name, FileName = c.Request.Name })
                        .ToList();
                }
            });

        var jobs = new Mock<IProcessingJobService>();
        jobs.Setup(j => j.UpdateProcessingJobAsync(It.IsAny<Guid>(), It.IsAny<object>(), It.IsAny<CancellationToken>()))
            .Callback((Guid _, object request, CancellationToken _) => JobUpdates.Enqueue(JsonSerializer.Serialize(request)))
            .Returns(Task.CompletedTask);

        var graphClientFactory = Mock.Of<IGraphClientFactory>();
        var spe = new Mock<SpeFileStore>(
            MockBehavior.Loose,
            new ContainerOperations(graphClientFactory, TestSpeOwnership.AllowAll(graphClientFactory), Mock.Of<ILogger<ContainerOperations>>()),
            new DriveItemOperations(graphClientFactory, TestSpeOwnership.AllowAll(graphClientFactory), Mock.Of<ILogger<DriveItemOperations>>()),
            new UploadSessionManager(graphClientFactory, TestSpeOwnership.AllowAll(graphClientFactory), Mock.Of<IHttpClientFactory>(), Mock.Of<ILogger<UploadSessionManager>>()),
            new UserOperations(graphClientFactory, Mock.Of<ILogger<UserOperations>>()),
            null!);
        spe.Setup(s => s.DownloadFileAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new MemoryStream(new byte[] { 1, 2, 3 }));
        spe.Setup(s => s.UploadSmallAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
            .Callback((string drive, string _, Stream _, CancellationToken _) => Uploads.Enqueue(drive))
            .ReturnsAsync((string _, string path, Stream _, CancellationToken _) => new FileHandleDto(
                $"item-{Guid.NewGuid():N}", path, null, 10, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null, false,
                $"https://contoso.sharepoint.com/{path}"));

        var converter = new Mock<IEmailToEmlConverter>();
        converter.Setup(c => c.ExtractAttachments(It.IsAny<Stream>())).Returns(() => new[]
        {
            Attachment("Settlement terms.pdf"),
            Attachment("Exhibit A.pdf"),
        });

        var appOnly = new Mock<IGenericEntityService>(MockBehavior.Loose);
        appOnly
            .Setup(e => e.RetrieveAsync("sprk_communication", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, Guid id, string[] _, CancellationToken _) =>
            {
                CommunicationReads.Enqueue(id);
                return communication(id)!;
            });
        appOnly
            .Setup(e => e.UpdateIfRowVersionMatchesAsync(
                "sprk_communication", It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Callback<string, Guid, string, Dictionary<string, object>, CancellationToken>((_, id, _, _, _) => MarkerWrites.Enqueue(id))
            .Returns(Task.CompletedTask);

        var loggers = new LoggerFactory(new ILoggerProvider[] { MirrorLogs });
        var shareWorld = SecureChildShareWorld.Standard();
        var services = new ServiceCollection();
        services.AddScoped(_ => spe.Object);
        services.AddScoped(_ => converter.Object);
        services.AddScoped(_ => new AttachmentFilterService(
            Options.Create(new EmailProcessingOptions()), NullLogger<AttachmentFilterService>.Instance));
        services.AddScoped(_ => Mock.Of<IPostUploadIndexingEnqueuer>());
        // Task 155e (F3): an attachments-only message's already-saved check, as UploadFinalizationAttachmentsOnlyTests composes it.
        services.AddScoped(_ => new Sprk.Bff.Api.Services.Office.OfficeStorageUploader(
            spe.Object, NullLogger<Sprk.Bff.Api.Services.Office.OfficeStorageUploader>.Instance));
        services.AddScoped(_ => containers ?? TestRecordContainerResolver.ForBusinessUnitContainers(_ => true));
        services.AddScoped(_ => new EmailDocumentFilingMirror(
            new RecordOwnershipResolverDouble(),
            SecureChildShareWorld.RestamperOver(() => shareWorld),
            SecureChildShareWorld.ReconcilerOver(() => shareWorld, new FakeRecordShareTable(), null!),
            appOnly.Object,
            loggers.CreateLogger<EmailDocumentFilingMirror>()));
        var provider = services.BuildServiceProvider();

        var jobSubmission = new Mock<JobSubmissionService>(
            MockBehavior.Loose,
            Options.Create(new ServiceBusOptions()),
            NullLogger<JobSubmissionService>.Instance,
            new Mock<ServiceBusClient>().Object);
        jobSubmission
            .Setup(j => j.SubmitJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        Worker = new UploadFinalizationWorker(
            loggers.CreateLogger<UploadFinalizationWorker>(),
            new InMemoryTenantCache(),
            new Mock<ServiceBusClient>().Object,
            provider.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(new ServiceBusOptions()),
            Options.Create(new GraphOptions()),
            documents.Object,
            jobs.Object,
            jobSubmission.Object,
            new ConfigurationBuilder().Build(),
            new RecordOwnershipResolverDouble());
    }

    public UploadFinalizationWorker Worker { get; }

    /// <summary>Every document create, with the id it was given, in order.</summary>
    public List<(CreateDocumentRequest Request, Guid Id)> Created { get; } = new();

    /// <summary>Every update of the job's row, as JSON, in order.</summary>
    public ConcurrentQueue<string> JobUpdates { get; } = new();

    /// <summary>The drive of every file the worker stored.</summary>
    public ConcurrentQueue<string> Uploads { get; } = new();

    /// <summary>Every app-only read of a communication (the create helper's look at C after a filed create).</summary>
    public ConcurrentQueue<Guid> CommunicationReads { get; } = new();

    /// <summary>Every conditional write of a communication's retry marker.</summary>
    public ConcurrentQueue<Guid> MarkerWrites { get; } = new();

    public RecordingLoggerProvider MirrorLogs { get; } = new();

    public static OfficeJobMessage Message(JsonElement payload) => new()
    {
        JobId = Guid.NewGuid(),
        JobType = OfficeJobType.UploadFinalization,
        CorrelationId = "corr-155c",
        IdempotencyKey = $"idem-155c-{Guid.NewGuid():N}",
        UserId = "5a5a5a5a-0000-4000-8000-00000000cafe",
        Attempt = 1,
        MaxAttempts = 3,
        Payload = payload,
    };

    private static EmailAttachmentInfo Attachment(string fileName)
    {
        var bytes = new byte[20_000];
        return new EmailAttachmentInfo
        {
            AttachmentId = Guid.NewGuid(),
            FileName = fileName,
            MimeType = "application/pdf",
            Content = new MemoryStream(bytes),
            SizeBytes = bytes.Length,
        };
    }
}
