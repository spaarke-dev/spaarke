using Microsoft.Extensions.Configuration;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Intake;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Services.Jobs;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;

/// <summary>
/// Task 022: one arrangement of the Console door's submit over an in-memory Dataverse: the bed's store and queue, an ownership double that
/// answers the acting user, a business unit with a container, and recording SPE/document doubles. Shared by the service's data-mutation tests and
/// the route's contract tests, so both run the REAL <see cref="IntakeRequestSubmitService"/>.
/// </summary>
internal sealed class IntakeSubmitTestWorld
{
    public const string Oid = "7a1c0000-0000-4000-8000-000000000001";
    public const string TenantOid = "7a1c0000-0000-4000-8000-0000000000ff";
    public const string FileName = "Acme NDA.docx";
    public const string SecretText = "CONFIDENTIAL-FILE-BYTES";
    public const string ContainerId = "b!container-of-the-business-unit";
    public const string SourceKey = "7a1c0000-0000-4000-8000-0000000000f1";
    public const string Key = "key-0001";

    public static readonly Guid TeamId = Guid.Parse("7a1c0000-0000-4000-8000-0000000000a1");
    public static readonly Guid SystemUserId = Guid.Parse("7a1c0000-0000-4000-8000-0000000000a2");
    public static readonly Guid BusinessUnitId = Guid.Parse("7a1c0000-0000-4000-8000-0000000000a3");

    public static readonly IntakeSubmitCaller Caller = new(Oid, TenantOid);

    public IntakeRunTestBed Bed { get; } = new(intakeStage: null);
    public Mock<IRecordOwnershipResolver> Owners { get; } = new();
    public Mock<ISpeFileOperations> Spe { get; } = new();
    public Mock<IDocumentDataverseService> Documents { get; } = new();
    public Mock<ISecurableEntityRegistry> Registry { get; } = new();
    public Mock<IRelocatedFileIndexing> Indexing { get; } = new();
    public List<RecordOwnershipContext> OwnerQuestions { get; } = new();
    public List<CreateDocumentRequest> DocumentCreates { get; } = new();
    public List<(string Container, string Path, byte[] Bytes, ConflictBehavior Conflict, int WritesBefore)> Uploads { get; } = new();
    public List<(string Step, int WritesBefore)> Steps { get; } = new();
    public Func<IntakeSubmitFile, Exception?>? UploadFault { get; set; }

    /// <summary>When set, the document create answers this fault; <see cref="DocumentCreateFaultLeavesRow"/> says whether a concurrent twin's row is there.</summary>
    public Exception? DocumentCreateFault { get; set; }

    /// <summary>True: the row exists (filed on the request) when the create faults, as when a twin of the same click created it first.</summary>
    public bool DocumentCreateFaultLeavesRow { get; set; }

    /// <summary>When set, the write of the document's file columns faults and writes nothing.</summary>
    public Exception? DocumentUpdateFault { get; set; }

    /// <summary>What the container holds, by item id: one item per path, as an upload that replaces.</summary>
    public Dictionary<string, (string Path, byte[] Bytes)> StoredFiles { get; } = new();

    /// <summary>Runs once, while a file is uploaded: another press of the same moment.</summary>
    public Func<Task>? DuringTheUpload { get; set; }

    public IntakeSubmitTestWorld(string? containerOfBusinessUnit = ContainerId)
    {
        Indexing
            .Setup(i => i.IndexBffUploadedDocumentAsync(It.IsAny<UploadedDocumentIndexRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(RelocatedFileIndexOutcome.Done("enqueued"));
        Owners
            .Setup(o => o.ResolveOwnerAsync(It.IsAny<RecordOwnershipContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((RecordOwnershipContext question, CancellationToken _) =>
            {
                OwnerQuestions.Add(question);
                return Owner is { } fixedAnswer ? fixedAnswer : RecordOwnerResolution.Owned(TeamId) with { CreatedByPerson = SystemUserId };
            });

        Registry
            .Setup(r => r.ClassifyEntityAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(EntitySecurability.NotSecurable);

        // The container resolver reads columns of the request the intake store does not (its owning business unit, its ancestor links):
        // the store's own column allow-list (task 020) is not this test's subject, so the table is not checked here.
        Bed.Dataverse.ColumnAllowList.Remove(IntakeRunStore.RequestEntity);

        // The platform fills the owning business unit of a team-owned row; the resolver reads it, then the unit's container.
        Bed.Dataverse.PlatformDefaults[IntakeRunStore.RequestEntity] =
            row => row["owningbusinessunit"] = new EntityReference("businessunit", BusinessUnitId);
        var unit = new Entity("businessunit", BusinessUnitId);
        if (containerOfBusinessUnit is not null)
        {
            unit["sprk_containerid"] = containerOfBusinessUnit;
        }

        Bed.Dataverse.Seed(unit);

        Spe.Setup(s => s.UploadSmallAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<ConflictBehavior>(), It.IsAny<CancellationToken>()))
            .Returns(async (string container, string path, Stream stream, ConflictBehavior conflict, CancellationToken _) =>
            {
                if (DuringTheUpload is { } other)
                {
                    DuringTheUpload = null;
                    await other();
                }

                using var copy = new MemoryStream();
                stream.CopyTo(copy);
                Uploads.Add((container, path, copy.ToArray(), conflict, Bed.Dataverse.Writes.Count));
                Steps.Add(("upload", Bed.Dataverse.Writes.Count));
                if (UploadFault?.Invoke(new IntakeSubmitFile(path, copy.ToArray(), null)) is { } fault)
                {
                    throw fault;
                }

                var item = StoredFiles.FirstOrDefault(f => f.Value.Path == path).Key ?? $"item-{StoredFiles.Count + 1}";
                StoredFiles[item] = (path, copy.ToArray());
                return new FileHandleDto(item, path, null, copy.Length, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, null, false, $"https://spe.test/{item}", container);
            });
        Spe.Setup(s => s.DeleteFileAsync(ContainerId, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, string item, CancellationToken _) => StoredFiles.Remove(item));

        Documents.Setup(d => d.CreateDocumentAsync(It.IsAny<CreateDocumentRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((CreateDocumentRequest request, CancellationToken _) =>
            {
                DocumentCreates.Add(request);
                Steps.Add(("create-document", Bed.Dataverse.Writes.Count));
                if (DocumentCreateFault is { } createFault && !DocumentCreateFaultLeavesRow)
                {
                    throw createFault;
                }

                if (Bed.Dataverse.All(IntakeRunStore.DocumentEntity).Any(d => d.Id == request.Id!.Value))
                {
                    throw new InvalidOperationException("duplicate key");
                }

                var row = new Entity(IntakeRunStore.DocumentEntity, request.Id!.Value)
                {
                    [IntakeRunStore.DocumentItemId] = request.FilePointer?.ItemId,
                    ["statecode"] = new OptionSetValue(0),
                    [IntakeRunStore.DocumentRequest] = new EntityReference(IntakeRunStore.RequestEntity, request.RelatedServiceRequestId!.Value),
                };
                if (request.AccessPermission is { } level)
                {
                    row["sprk_accesspermission"] = new OptionSetValue(level);
                }

                Bed.Dataverse.Seed(row);
                return DocumentCreateFault is { } twinFault ? throw twinFault : request.Id!.Value.ToString();
            });
        Documents.Setup(d => d.UpdateDocumentAsync(It.IsAny<string>(), It.IsAny<UpdateDocumentRequest>(), It.IsAny<CancellationToken>()))
            .Callback((string id, UpdateDocumentRequest update, CancellationToken _) =>
            {
                Steps.Add(("update-document", Bed.Dataverse.Writes.Count));
                if (DocumentUpdateFault is { } fault)
                {
                    throw fault;
                }

                var row = Bed.Dataverse.Get(IntakeRunStore.DocumentEntity, Guid.Parse(id));
                row["sprk_hasfile"] = update.HasFile ?? false;
                Bed.Dataverse.Seed(row);
            })
            .Returns(Task.CompletedTask);
    }

    /// <summary>When set, every ownership question gets this answer (a refusal, or an owned answer with no team).</summary>
    public RecordOwnerResolution? Owner { get; set; }

    public IntakeRequestSubmitService Service()
    {
        var entities = Bed.Dataverse.Object;
        var store = Bed.Store;
        var starter = new IntakeRunStarter(store, Bed.Jobs.Object, Bed.Time, Bed.Logs.CreateLogger<IntakeRunStarter>());
        var containers = new RecordContainerResolver(Registry.Object, entities, Bed.Logs.CreateLogger<RecordContainerResolver>());
        return new IntakeRequestSubmitService(
            store, starter, entities, Owners.Object, containers, Spe.Object, Documents.Object, Indexing.Object, Bed.Jobs.Object,
            Bed.Logs.CreateLogger<IntakeRequestSubmitService>());
    }

    public Task<IntakeSubmitResult> Submit(
        string key = Key, string sourceKey = SourceKey, int? type = FrontDoorIntake.NdaRequestType, string fileName = FileName, string text = SecretText) =>
        Service().SubmitAsync(
            new IntakeSubmission(IntakeSubmitEndpoints.ConsolePass, IntakeChannels.Console, Caller, key, sourceKey, type,
                new IntakeSubmitFile(fileName, System.Text.Encoding.UTF8.GetBytes(text), "application/vnd.openxmlformats-officedocument.wordprocessingml.document"),
                new IntakeFileOrigin.OwnUpload()),
            "trace-1", CancellationToken.None);

    public IReadOnlyList<WriteRecord> Writes => Bed.Dataverse.Writes;

    public int RunJobsSent => Bed.Enqueued.Count(j => j.JobType == IntakeRunJobHandler.JobTypeName);
}
