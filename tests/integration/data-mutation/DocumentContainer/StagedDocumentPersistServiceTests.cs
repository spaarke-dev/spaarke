// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/DocumentContainer/**`
//   - Justification: spaarkeai-mcp-bff-api-r3 task 022 — the server-side save of a staged file writes an SPE item, a sprk_document
//     row, its pointer and two queued jobs, as the caller. Each test pins what is written (and where), and what is removed again
//     when a later step fails (the wizard's _deleteUnattachedDocument), so the Copilot save cannot drift from the wizard's.
//
// Doubles are module boundaries only (ADR-038 §4): the REAL RecordContainerResolver and DocumentContainerRelocator over the
// document-pointer world (DocumentContainerRelocatorTests.Rig), SpeFileStore at its virtual methods, the REAL UploadAttribution
// over an in-memory cache, the REAL RecordCreationService over the route suites' collaborators (RouteRecordCreation) and the
// scripted caller's Dataverse, the REAL AuthorizationService + OperationAccessRule over IAccessDataSource, the caller-rights probe
// (RecordingProbe), the indexing facade (PublicContracts, ADR-013) and JobSubmissionService (Service Bus). No HttpMessageHandler.

using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Core.Auth;
using Spaarke.Core.Auth.Rules;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services;
using Sprk.Bff.Api.Services.Ai.Jobs;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Dataverse.FieldMapping;
using Sprk.Bff.Api.Services.Documents;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using Events = Sprk.Bff.Api.Tests.Api.Events.EventEndpointsAuthorizationContractTests;
using Relocation = Sprk.Bff.Api.Tests.DataMutation.DocumentContainer.DocumentContainerRelocatorTests;

namespace Sprk.Bff.Api.Tests.DataMutation.DocumentContainer;

public class StagedDocumentPersistServiceTests
{
    [Fact]
    public async Task SaveAsync_ToAMatterTheCallerCanWrite_UploadsIntoTheMattersContainer_CreatesTheLinkedRow_AttachesIt_AndQueuesIndexAndProfile()
    {
        var rig = new StagedSaveRig();

        var result = await rig.SaveAsync(rig.Request());

        result.Should().Be(new StagedDocumentSaveResult(result.DocumentId, null));
        result.Saved.Should().BeTrue();
        var document = result.DocumentId!.Value;

        var upload = rig.Uploads.Should().ContainSingle().Subject;
        upload.Drive.Should().Be(Relocation.CustomerA1Container, "the plain matter's own business unit stamps that container");
        upload.Name.Should().Be(StagedSaveRig.FileName);
        upload.Conflict.Should().Be(ConflictBehavior.Rename, "an upload never replaces a same-named file and never drops this one");
        upload.Bytes.Should().Equal(StagedSaveRig.Bytes);

        var (table, created, fields) = rig.AppOnlyCreates.Should().ContainSingle().Subject;
        table.Should().Be("sprk_document");
        created.Should().Be(document);
        fields["sprk_documentname"]!.ToString().Should().Be(StagedSaveRig.FileName);
        fields["sprk_filename"]!.ToString().Should().Be(StagedSaveRig.FileName);
        fields.Keys.Should().Contain(k => k.StartsWith("sprk_Matter@odata.bind", StringComparison.Ordinal));
        fields.Keys.Should().NotContain(k => k.StartsWith("sprk_graph", StringComparison.OrdinalIgnoreCase), "the pointer is the attach's");

        var stamp = rig.World.Updates.Should().ContainSingle(u => u.Id == document).Subject;
        stamp.Fields["sprk_graphdriveid"].Should().Be(Relocation.CustomerA1Container);
        stamp.Fields["sprk_graphitemid"].Should().Be(StagedSaveRig.UploadedItem);

        var index = rig.IndexRequests.Should().ContainSingle().Subject;
        index.DocumentId.Should().Be(document.ToString("D"));
        index.UploaderObjectId.Should().Be(Relocation.Creator);
        index.CallerTenantId.Should().Be(StagedSaveRig.Tenant);
        index.FirstIndex.Should().BeTrue();

        var profile = rig.Submitted.Should().ContainSingle().Subject;
        profile.JobType.Should().Be(AppOnlyDocumentAnalysisJobHandler.JobTypeName);
        profile.SubjectId.Should().Be(document.ToString());
        profile.IdempotencyKey.Should().Be(AppOnlyDocumentAnalysisJobHandler.ProfileIdempotencyKey(document));
        profile.CorrelationId.Should().Be(StagedSaveRig.Correlation);
        profile.Payload!.RootElement.GetProperty("Source").GetString().Should().Be(StagedDocumentPersistService.ProfileSource);
        rig.Deletes.Should().BeEmpty();
    }

    [Fact]
    public async Task SaveAsync_WhenAnotherRecordsFileHasTheName_SavesUnderTheFreeName_AndTheDocumentKeepsTheUsersName()
    {
        const string stored = "stored under a free name 1.pdf";
        var rig = new StagedSaveRig { StoredName = stored };

        var result = await rig.SaveAsync(rig.Request());

        result.Saved.Should().BeTrue(result.WarningCode);
        rig.Uploads.Should().ContainSingle().Which.Name.Should().Be(StagedSaveRig.FileName);
        var fields = rig.AppOnlyCreates.Should().ContainSingle().Subject.Fields;
        fields["sprk_documentname"]!.ToString().Should().Be(StagedSaveRig.FileName, "the name the user knows the file by");
        fields["sprk_filename"]!.ToString().Should().Be(stored, "the name of the stored file");
        rig.World.Updates.Should().ContainSingle(u => u.Id == result.DocumentId).Which.Fields["sprk_graphitemid"].Should().Be(StagedSaveRig.UploadedItem);
        rig.FileDeletes.Should().BeEmpty();
    }

    [Fact]
    public async Task SaveAsync_ToAProject_LinksTheRowThroughTheProjectBind()
    {
        var rig = new StagedSaveRig();

        var result = await rig.SaveAsync(rig.Request(table: "sprk_project", record: StagedSaveRig.Project));

        result.Saved.Should().BeTrue(result.WarningCode);
        rig.Uploads.Should().ContainSingle().Which.Drive.Should().Be(Relocation.CustomerA1Container);
        rig.AppOnlyCreates.Should().ContainSingle().Which.Fields.Keys
            .Should().Contain(k => k.StartsWith("sprk_Project@odata.bind", StringComparison.Ordinal));
        rig.World.Updates.Should().ContainSingle(u => u.Id == result.DocumentId);
    }

    [Fact]
    public async Task SaveAsync_ToASecureMatterWithItsOwnContainer_UploadsIntoThatContainer()
    {
        var rig = new StagedSaveRig();

        var result = await rig.SaveAsync(rig.Request(record: Relocation.SecureMatter));

        rig.Uploads.Should().ContainSingle().Which.Drive.Should().Be(Relocation.SecureContainer);
        result.Saved.Should().BeTrue(result.WarningCode);
    }

    [Fact]
    public async Task SaveAsync_ASecureMatterWithNoContainer_IsRefusedWithTheResolversCode_AndNothingIsUploadedOrCreated()
    {
        var rig = new StagedSaveRig();
        rig.World.Rows[("sprk_matter", StagedSaveRig.SecureMatterWithoutContainer)] = new Entity("sprk_matter", StagedSaveRig.SecureMatterWithoutContainer)
        {
            ["sprk_issecure"] = true,
            ["owningbusinessunit"] = new EntityReference("businessunit", Relocation.CustomerA),
        };

        var result = await rig.SaveAsync(rig.Request(record: StagedSaveRig.SecureMatterWithoutContainer));

        result.Should().Be(new StagedDocumentSaveResult(null, "secure_record_container_missing"));
        rig.AssertNothingWritten();
    }

    [Fact]
    public async Task SaveAsync_WhenTheUploadFails_ReturnsTheUploadWarning_AndCreatesNoRow()
    {
        var rig = new StagedSaveRig { UploadFault = new InvalidOperationException("Graph unavailable") };

        var result = await rig.SaveAsync(rig.Request());

        result.Should().Be(new StagedDocumentSaveResult(null, StagedDocumentSaveCodes.UploadFailed));
        rig.AppOnlyCreates.Should().BeEmpty();
        rig.FileDeletes.Should().BeEmpty("nothing was stored");
        rig.Submitted.Should().BeEmpty();
    }

    [Fact]
    public async Task SaveAsync_WhenTheNameIsTaken_ReturnsTheNameTakenWarning_AndNeverLogsTheNameTheCollisionCarries()
    {
        // The real collision's message names the file (UploadSessionManager's 409 translation).
        var rig = new StagedSaveRig
        {
            UploadFault = new SpaarkeStorageException(
                $"A file named '{StagedSaveRig.FileName}' already exists in this location.", statusCode: 409, errorCode: "nameAlreadyExists"),
        };

        var result = await rig.SaveAsync(rig.Request());

        result.Should().Be(new StagedDocumentSaveResult(null, StagedDocumentSaveCodes.FileNameTaken));
        rig.FileDeletes.Should().BeEmpty("the existing same-named file is never touched");
        rig.AppOnlyCreates.Should().BeEmpty();
        rig.Log.Lines.Should().NotBeEmpty();
        rig.Log.Lines.Should().NotContain(line => line.Contains(StagedSaveRig.Sentinel, StringComparison.Ordinal));
    }

    [Fact]
    public async Task SaveAsync_WhenTheUploadCannotBeAttributed_RemovesTheUpload_AndCreatesNoRow()
    {
        var rig = new StagedSaveRig { AttributionWriteFaults = true };

        var result = await rig.SaveAsync(rig.Request());

        result.Should().Be(new StagedDocumentSaveResult(null, StagedDocumentSaveCodes.AttributionUnavailable));
        rig.FileDeletes.Should().ContainSingle().Which.Should().Be((Relocation.CustomerA1Container, StagedSaveRig.UploadedItem));
        rig.AppOnlyCreates.Should().BeEmpty();
    }

    [Fact]
    public async Task SaveAsync_WhenTheDocumentCreateIsRefused_ReturnsTheCreateWarning_AndAttachesNothing()
    {
        var rig = new StagedSaveRig();
        rig.Caller.Held.Remove("prvCreatesprk_document");

        var result = await rig.SaveAsync(rig.Request());

        result.Should().Be(new StagedDocumentSaveResult(null, StagedDocumentSaveCodes.DocumentCreateRefused));
        rig.AppOnlyCreates.Should().BeEmpty();
        rig.World.Updates.Should().BeEmpty();
        rig.Submitted.Should().BeEmpty();
        rig.FileDeletes.Should().ContainSingle("a file no document keeps would make every retry a name collision")
            .Which.Should().Be((Relocation.CustomerA1Container, StagedSaveRig.UploadedItem));
    }

    [Fact]
    public async Task SaveAsync_WhenTheCallerMayNotWriteTheNewRow_RemovesTheRowAsTheCaller_AndAttachesNothing()
    {
        var rig = new StagedSaveRig { DocumentRights = AccessRights.Read };

        var result = await rig.SaveAsync(rig.Request());

        result.Should().Be(new StagedDocumentSaveResult(null, StagedDocumentSaveCodes.AttachRefused));
        var created = rig.AppOnlyCreates.Should().ContainSingle().Subject.Id;
        rig.Deletes.Should().ContainSingle().Which.Should().Be($"sprk_documents({created:D})");
        rig.FileDeletes.Should().ContainSingle().Which.Should().Be((Relocation.CustomerA1Container, StagedSaveRig.UploadedItem));
        rig.World.Updates.Should().BeEmpty();
        rig.IndexRequests.Should().BeEmpty();
        rig.Submitted.Should().BeEmpty();
    }

    [Fact]
    public async Task SaveAsync_WhenTheAttachIsRefused_RemovesTheRow_AndQueuesNothing()
    {
        // The row says another person created it, so the relocator's creator check refuses the attach.
        var rig = new StagedSaveRig { CreatedRowCreator = Relocation.OtherPerson };

        var result = await rig.SaveAsync(rig.Request());

        result.Should().Be(new StagedDocumentSaveResult(null, StagedDocumentSaveCodes.AttachRefused));
        rig.Deletes.Should().ContainSingle();
        rig.FileDeletes.Should().ContainSingle();
        rig.World.Updates.Should().BeEmpty();
        rig.IndexRequests.Should().BeEmpty();
        rig.Submitted.Should().BeEmpty();
    }

    [Fact]
    public async Task SaveAsync_WhenTheRemovalOfAnUnattachedRowFails_StillReturnsTheAttachWarning()
    {
        var rig = new StagedSaveRig { DocumentRights = AccessRights.Read, DeleteFault = new HttpRequestException("Dataverse unavailable") };

        var result = await rig.SaveAsync(rig.Request());

        result.Should().Be(new StagedDocumentSaveResult(null, StagedDocumentSaveCodes.AttachRefused));
    }

    [Fact]
    public async Task SaveAsync_WhenTheIndexIsNotQueued_KeepsTheDocument_AndWarns()
    {
        var rig = new StagedSaveRig { IndexAnswer = RelocatedFileIndexOutcome.Pending("Service Bus unavailable") };

        var result = await rig.SaveAsync(rig.Request());

        result.Saved.Should().BeTrue();
        result.WarningCode.Should().Be(StagedDocumentSaveCodes.IndexNotQueued);
        rig.Deletes.Should().BeEmpty();
        rig.Submitted.Should().ContainSingle("the profile is still queued");
    }

    [Fact]
    public async Task SaveAsync_WhenTheProfileIsNotQueued_KeepsTheDocument_AndWarns()
    {
        var rig = new StagedSaveRig { SubmitFault = new InvalidOperationException("Service Bus unavailable") };

        var result = await rig.SaveAsync(rig.Request());

        result.Saved.Should().BeTrue();
        result.WarningCode.Should().Be(StagedDocumentSaveCodes.ProfileNotQueued);
        rig.World.Updates.Should().ContainSingle(u => u.Id == result.DocumentId);
    }

    [Fact]
    public async Task SaveAsync_CancelledAfterTheRowIsCreated_StillAttachesAndQueues_AndReturnsTheSavedDocument()
    {
        // The tool call is cancelled (the host's budget, the user) while the row is being created: the save still ends in a
        // defined outcome — never a row without its file, never a saved document whose id is lost.
        using var cancel = new CancellationTokenSource();
        var rig = new StagedSaveRig { OnDocumentCreated = cancel.Cancel };

        var result = await rig.SaveAsync(rig.Request(), ct: cancel.Token);

        result.Should().Be(new StagedDocumentSaveResult(result.DocumentId, null));
        result.Saved.Should().BeTrue();
        rig.World.Updates.Should().ContainSingle(u => u.Id == result.DocumentId);
        rig.Deletes.Should().BeEmpty();
        rig.FileDeletes.Should().BeEmpty();
        rig.Submitted.Should().ContainSingle();
    }

    [Fact]
    public async Task SaveAsync_WhenTheClientHangsUpAfterTheRowIsCreated_StillAttaches()
    {
        // Seen live with a 30 MB create: Copilot ends the request at about 30 s while the last file is being attached. The tool passes
        // CancellationToken.None, but the attach's document check ran under the request's RequestAborted, so the file was removed again.
        using var hangUp = new CancellationTokenSource();
        var rig = new StagedSaveRig { OnDocumentCreated = hangUp.Cancel };
        var http = rig.Http();
        http.RequestAborted = hangUp.Token;

        var result = await rig.SaveAsync(rig.Request(), http, CancellationToken.None);

        result.Should().Be(new StagedDocumentSaveResult(result.DocumentId, null));
        result.Saved.Should().BeTrue();
        rig.World.Updates.Should().ContainSingle(u => u.Id == result.DocumentId);
        rig.Deletes.Should().BeEmpty();
        rig.FileDeletes.Should().BeEmpty();
    }

    [Fact]
    public async Task SaveAsync_CancelledBeforeAnything_IsCancelled_AndNothingIsWritten()
    {
        using var cancel = new CancellationTokenSource();
        await cancel.CancelAsync();
        var rig = new StagedSaveRig();

        var act = () => rig.SaveAsync(rig.Request(), ct: cancel.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        rig.AssertNothingWritten();
    }

    [Fact]
    public async Task SaveAsync_NeverLogsTheFileName()
    {
        // A refused attach (row removed), an index that was not queued, an upload and a create whose faults name the file, and a
        // full save: every log line they write.
        var rigs = new[]
        {
            new StagedSaveRig { DocumentRights = AccessRights.Read },
            new StagedSaveRig { IndexAnswer = RelocatedFileIndexOutcome.Pending("Service Bus unavailable") },
            new StagedSaveRig { UploadFault = new InvalidOperationException($"Graph refused '{StagedSaveRig.FileName}'") },
            new StagedSaveRig { CreateFault = new InvalidOperationException($"Dataverse refused sprk_documentname '{StagedSaveRig.FileName}'") },
            new StagedSaveRig(),
        };
        foreach (var each in rigs)
        {
            await each.SaveAsync(each.Request());
        }

        var lines = rigs.SelectMany(r => r.Log.Lines).ToList();
        lines.Should().NotBeEmpty();
        lines.Should().NotContain(line => line.Contains(StagedSaveRig.Sentinel, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("sprk_event")]
    [InlineData("")]
    public async Task SaveAsync_ToATableThatIsNotAMatterOrProject_IsRefused_AndNothingIsRead(string table)
    {
        var rig = new StagedSaveRig();

        var result = await rig.SaveAsync(rig.Request(table: table));

        result.Should().Be(new StagedDocumentSaveResult(null, StagedDocumentSaveCodes.InvalidRequest));
        rig.Probe.RightsCalls.Should().BeEmpty();
        rig.AssertNothingWritten();
    }

    [Theory]
    [InlineData("folder/brief.pdf")]
    [InlineData("..")]
    [InlineData("a:b.pdf")]
    [InlineData("a..b.pdf")]
    public async Task SaveAsync_AFileNameThatIsNotOneSafeName_IsRefused_AndNothingIsRead(string fileName)
    {
        var rig = new StagedSaveRig();

        var result = await rig.SaveAsync(rig.Request(fileName: fileName));

        result.Should().Be(new StagedDocumentSaveResult(null, StagedDocumentSaveCodes.InvalidRequest));
        rig.Probe.RightsCalls.Should().BeEmpty();
        rig.AssertNothingWritten();
    }
}

/// <summary>
/// The composition <see cref="StagedDocumentPersistService"/> runs in, over the document-pointer world: a plain matter and a plain
/// project in business unit A1 (container <see cref="Relocation.CustomerA1Container"/>), the secure matter with its own container,
/// and a caller (the world's creator) who may add content to each and write the rows it creates. Shared with the auth suite.
/// </summary>
internal sealed class StagedSaveRig
{
    public const string Tenant = "22a00000-0000-4000-8000-0000000000aa";
    public const string Correlation = "corr-022";
    public const string UploadedItem = "01STAGEDUPLOAD";

    /// <summary>A file name that must never appear in a log line.</summary>
    public const string Sentinel = "SENTINEL-7f3c-privileged";

    public static readonly string FileName = $"{Sentinel}.pdf";
    public static readonly byte[] Bytes = [0x25, 0x50, 0x44, 0x46, 0x2D, 0x31];
    public static readonly Guid Project = Guid.Parse("22b00000-0000-4000-8000-0000000000b1");
    public static readonly Guid SecureMatterWithoutContainer = Guid.Parse("22b00000-0000-4000-8000-0000000000b2");

    public StagedSaveRig()
    {
        World = Relocation.Environment();
        World.Rows[("sprk_project", Project)] = new Entity("sprk_project", Project)
        {
            ["sprk_issecure"] = false,
            ["owningbusinessunit"] = new EntityReference("businessunit", Relocation.CustomerA1),
        };
        Relocation_ = new Relocation.Rig(World);
        Relocation_.Spe.Setup(s => s.UploadSmallAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<ConflictBehavior>(), It.IsAny<CancellationToken>()))
            .Returns((string drive, string name, Stream content, ConflictBehavior conflict, CancellationToken _) =>
            {
                if (UploadFault is { } fault)
                {
                    return Task.FromException<FileHandleDto?>(fault);
                }

                using var copy = new MemoryStream();
                content.CopyTo(copy);
                Uploads.Add((drive, name, conflict, copy.ToArray()));
                // The BFF identity uploaded it (app-only): Graph names the application, not the caller.
                var storedName = StoredName ?? name;
                World.Items[(drive, UploadedItem)] = new SpeItemCreator(storedName, null, Relocation.BffApplication, copy.Length);
                return Task.FromResult<FileHandleDto?>(new FileHandleDto(
                    UploadedItem, storedName, null, copy.Length, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, null, false, null, drive));
            });
        Relocation_.Spe.Setup(s => s.DeleteFileAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string drive, string item, CancellationToken _) =>
            {
                FileDeletes.Add((drive, item));
                return true;
            });

        foreach (var (set, id) in new[] { ("sprk_matters", Relocation.PlainMatter), ("sprk_matters", Relocation.SecureMatter),
                     ("sprk_matters", SecureMatterWithoutContainer), ("sprk_projects", Project) })
        {
            Probe.Grant(set, id, AccessRights.Read | AccessRights.Write | AccessRights.AppendTo);
        }

        AppOnly.Setup(a => a.UpdateRecordFieldsAsync(
                It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<CancellationToken>(), It.IsAny<Guid?>()))
            .Callback<string, Guid, Dictionary<string, object?>, CancellationToken, Guid?>((table, id, fields, _, _) =>
            {
                if (CreateFault is { } createFault)
                {
                    throw createFault;
                }

                AppOnlyCreates.Add((table, id, fields));
                if (table == "sprk_document")
                {
                    // The created row, as the relocator reads it back: filed under the record the bind names.
                    var row = TestRecordContainerResolver.DocumentPointerWorld.Document(id, CreatedRowCreator, Relocation.CustomerA);
                    var bind = fields.Keys.Single(k => k.EndsWith("@odata.bind", StringComparison.Ordinal) && k.StartsWith("sprk_", StringComparison.Ordinal)
                        && (k.StartsWith("sprk_Matter", StringComparison.Ordinal) || k.StartsWith("sprk_Project", StringComparison.Ordinal)));
                    var path = fields[bind] is JsonElement e ? e.GetString()! : fields[bind]!.ToString()!;
                    var target = Guid.Parse(path[(path.IndexOf('(') + 1)..^1]);
                    row[bind.StartsWith("sprk_Matter", StringComparison.Ordinal) ? "sprk_matter" : "sprk_project"] =
                        new EntityReference(bind.StartsWith("sprk_Matter", StringComparison.Ordinal) ? "sprk_matter" : "sprk_project", target);
                    World.Rows[("sprk_document", id)] = row;
                    OnDocumentCreated?.Invoke();
                }
            })
            .Returns(Task.CompletedTask);
    }

    public TestRecordContainerResolver.DocumentPointerWorld World { get; }

    private Relocation.Rig Relocation_ { get; }

    public Relocation.Rig.FaultableAttribution Attribution => Relocation_.Attribution;

    /// <summary>Recording who an upload was for faults (a Redis outage at write time).</summary>
    public bool AttributionWriteFaults { get; init; }

    public Events.RecordingProbe Probe { get; } = new();

    public SecureChildOwnershipAiToolTests.ScriptedUserClient Caller { get; } = new(TestRecordContainerResolver.PointerWorldCreator);

    public Mock<IFieldMappingDataverseService> AppOnly { get; } = new(MockBehavior.Loose);

    public List<(string Drive, string Name, ConflictBehavior Conflict, byte[] Bytes)> Uploads { get; } = new();

    public List<(string Drive, string Item)> FileDeletes { get; } = new();

    public List<(string Table, Guid Id, Dictionary<string, object?> Fields)> AppOnlyCreates { get; } = new();

    public List<string> Deletes { get; } = new();

    public List<UploadedDocumentIndexRequest> IndexRequests { get; } = new();

    public List<JobContract> Submitted { get; } = new();

    public ListLogger Log { get; } = new();

    public Exception? UploadFault { get; init; }

    /// <summary>The free name the store picks when the asked one is taken; null stores the file under the asked name.</summary>
    public string? StoredName { get; init; }

    public Exception? DeleteFault { get; init; }

    public Exception? SubmitFault { get; init; }

    /// <summary>Throws from the app-only create write (a Dataverse fault).</summary>
    public Exception? CreateFault { get; init; }

    /// <summary>Runs once the <c>sprk_document</c> row exists (a cancellation mid-save).</summary>
    public Action? OnDocumentCreated { get; init; }

    public RelocatedFileIndexOutcome IndexAnswer { get; init; } = RelocatedFileIndexOutcome.Done("index job enqueued");

    /// <summary>The caller's rights on the document rows it creates (the attach route's Write gate).</summary>
    public AccessRights DocumentRights { get; init; } = AccessRights.Read | AccessRights.Write;

    /// <summary>Who the created row says created it (default: the caller's systemuser).</summary>
    public Guid? CreatedRowCreator { get; init; }

    public StagedDocumentSaveRequest Request(
        string table = "sprk_matter", Guid? record = null, string? fileName = null, string? oid = null, string? tenant = null) =>
        new(tenant ?? Tenant, oid ?? Relocation.Creator, table, record ?? Relocation.PlainMatter, fileName ?? FileName, Bytes, Correlation);

    /// <summary>The request's caller: the world's creator in <see cref="Tenant"/>, with a bearer token unless told otherwise.</summary>
    public HttpContext Http(string? oid = null, string? tenant = null, bool withToken = true)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        var access = new Mock<IAccessDataSource>(MockBehavior.Strict);
        access.Setup(a => a.GetUserAccessAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string userId, string resourceId, string? _, CancellationToken _) =>
                new AccessSnapshot { UserId = userId, ResourceId = resourceId, AccessRights = DocumentRights });
        services.AddSingleton(access.Object);
        services.AddScoped<IAuthorizationRule, OperationAccessRule>();
        services.AddScoped<AuthorizationService>();
        AllVisibleDocumentNarrowing.UseAllVisibleDocumentNarrowing(services);

        var http = new DefaultHttpContext
        {
            RequestServices = services.BuildServiceProvider(),
            User = new ClaimsPrincipal(new ClaimsIdentity(
                new[] { new Claim("oid", oid ?? Relocation.Creator), new Claim("tid", tenant ?? Tenant) }, "Test")),
            TraceIdentifier = Correlation,
        };
        if (withToken)
        {
            http.Request.Headers.Authorization = "Bearer caller-token";
        }

        return http;
    }

    public Task<StagedDocumentSaveResult> SaveAsync(
        StagedDocumentSaveRequest request, HttpContext? http = null, CancellationToken ct = default)
    {
        http ??= Http();
        return Service(http).SaveAsync(request, http, ct);
    }

    public void AssertNothingWritten()
    {
        Uploads.Should().BeEmpty();
        AppOnlyCreates.Should().BeEmpty();
        World.Updates.Should().BeEmpty();
        Submitted.Should().BeEmpty();
        IndexRequests.Should().BeEmpty();
    }

    private StagedDocumentPersistService Service(HttpContext http)
    {
        var indexing = new Mock<IRelocatedFileIndexing>(MockBehavior.Strict);
        indexing.Setup(i => i.IndexBffUploadedDocumentAsync(It.IsAny<UploadedDocumentIndexRequest>(), It.IsAny<CancellationToken>()))
            .Callback<UploadedDocumentIndexRequest, CancellationToken>((request, _) => IndexRequests.Add(request))
            .ReturnsAsync(() => IndexAnswer);

        var submitter = new Mock<JobSubmissionService>(
            MockBehavior.Loose,
            Options.Create(new Sprk.Bff.Api.Configuration.ServiceBusOptions
            {
                QueueName = "test-jobs",
                ConnectionString = "Endpoint=sb://test.servicebus.windows.net/;SharedAccessKeyName=k;SharedAccessKey=v",
            }),
            Mock.Of<ILogger<JobSubmissionService>>(),
            new Mock<Azure.Messaging.ServiceBus.ServiceBusClient>().Object);
        submitter.Setup(s => s.SubmitJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>()))
            .Returns((JobContract job, CancellationToken ct) =>
            {
                // As the Service Bus sender: a cancelled token is not sent.
                if (ct.IsCancellationRequested)
                {
                    return Task.FromCanceled(ct);
                }

                if (SubmitFault is { } fault)
                {
                    return Task.FromException(fault);
                }

                Submitted.Add(job);
                return Task.CompletedTask;
            });

        return new StagedDocumentPersistService(
            Probe,
            Relocation_.Resolver,
            Relocation_.Spe.Object,
            AttributionWriteFaults ? new RecordFaultingAttribution() : Attribution,
            Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership.RouteRecordCreation.Default(
                new RecordOwnershipResolverDouble(), AppOnly.Object),
            new DeleteRecordingClient(Caller, this),
            http.RequestServices.GetRequiredService<AuthorizationService>(),
            Relocation_.Relocator,
            indexing.Object,
            Mock.Of<IIdempotencyService>(),
            new NotificationService(Mock.Of<IGenericEntityService>(), NullLogger<NotificationService>.Instance),
            submitter.Object,
            Log);
    }

    /// <summary>The caller's Dataverse: the scripted caller, with each DELETE recorded (the wizard's best-effort row removal).</summary>
    private sealed class DeleteRecordingClient(IDataverseUserClient inner, StagedSaveRig rig) : IDataverseUserClient
    {
        public Task<DataverseUserResponse> GetAsync(string relativePath, CancellationToken cancellationToken) => inner.GetAsync(relativePath, cancellationToken);

        public Task<DataverseUserResponse> GetWithFormattedValuesAsync(string relativePath, CancellationToken cancellationToken) =>
            inner.GetWithFormattedValuesAsync(relativePath, cancellationToken);

        public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, CancellationToken cancellationToken) =>
            inner.PostAsync(absoluteApiPath, jsonBody, cancellationToken);

        public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, bool preferRepresentation, CancellationToken cancellationToken) =>
            inner.PostAsync(absoluteApiPath, jsonBody, preferRepresentation, cancellationToken);

        public Task<DataverseUserResponse> PatchAsync(string relativePath, string jsonBody, CancellationToken cancellationToken) =>
            inner.PatchAsync(relativePath, jsonBody, cancellationToken);

        public Task<DataverseUserResponse> DeleteAsync(string relativePath, CancellationToken cancellationToken)
        {
            rig.Deletes.Add(relativePath);
            return rig.DeleteFault is { } fault
                ? Task.FromException<DataverseUserResponse>(fault)
                : Task.FromResult(new DataverseUserResponse { StatusCode = 204, IsSuccess = true });
        }
    }

    /// <summary><see cref="UploadAttribution"/> whose WRITE faults.</summary>
    private sealed class RecordFaultingAttribution() : UploadAttribution(new Sprk.Bff.Api.Infrastructure.Cache.TenantCache(
        new Microsoft.Extensions.Caching.Distributed.MemoryDistributedCache(Options.Create(new Microsoft.Extensions.Caching.Memory.MemoryDistributedCacheOptions())),
        NullLogger<Sprk.Bff.Api.Infrastructure.Cache.TenantCache>.Instance))
    {
        public override Task RecordItemAsync(string tenantId, string callerObjectId, string drive, string item, CancellationToken ct = default)
            => Task.FromException(new TimeoutException("Redis unavailable"));
    }

    /// <summary>Every formatted log line of the service (the ADR-015 sentinel check reads them).</summary>
    internal sealed class ListLogger : ILogger<StagedDocumentPersistService>
    {
        public List<string> Lines { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Lines.Add(formatter(state, exception) + (exception is null ? string.Empty : " " + exception.Message));
    }
}
