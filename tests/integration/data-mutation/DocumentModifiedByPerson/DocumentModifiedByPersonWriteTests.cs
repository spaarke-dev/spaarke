// GitHub #3677, "Modified by" write path (owner decision 2026-12-07): the BFF writes documents app-only, so modifiedby is its
// application user; the person behind a change a PERSON made is stamped in sprk_modifiedbyperson, and a SYSTEM write (indexing, AI
// profile, finalization) stamps nobody so the column keeps the last person's stamp.
//
// What is real: the PUT route (REAL Program, filter, re-file core) over a stated caller; the Office persistence; the RAG indexing
// job handler; the check-in service over a hand-written Dataverse Web API wire. Faked at the boundary: Dataverse itself. The SDK
// payload (Entity / odata.bind) is built by the shared column class, pinned directly below, because the SDK client needs a live
// connection.

using System.Collections.Concurrent;
using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Azure.Core;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Models.Office;
using Sprk.Bff.Api.Services;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Documents;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Jobs.Handlers;
using Sprk.Bff.Api.Services.Office;
using Sprk.Bff.Api.Telemetry;
using Sprk.Bff.Api.Tests.AccessControl;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using JobStatus = Sprk.Bff.Api.Services.Jobs.JobStatus;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.DocumentModifiedByPerson;

/// <summary>
/// <c>PUT /api/v1/documents/{id}</c>, the REAL mapped route: the signed-in caller is stamped as the modifier person, and a body
/// cannot name one.
/// </summary>
public sealed class DocumentPutModifiedByPersonTests : IClassFixture<DocumentRefileTargetNarrowingFixture>
{
    private const string AllRights = "ReadAccess,WriteAccess,AppendToAccess";

    private readonly DocumentRefileTargetNarrowingFixture _fixture;
    private readonly ConcurrentBag<UpdateDocumentRequest> _updates = new();

    public DocumentPutModifiedByPersonTests(DocumentRefileTargetNarrowingFixture fixture)
    {
        _fixture = fixture;
        _fixture.Reset();
        _fixture.OnDocumentUpdated = (_, request) => _updates.Add(request);
    }

    private async Task<HttpResponseMessage> PutAsync(object body)
    {
        using var client = _fixture.CreateClient(AllRights, NarrowingCallerMode.Internal);
        return await client.PutAsync($"/api/v1/documents/{DocumentRefileTargetNarrowingFixture.Refiled}",
            new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"));
    }

    [Fact]
    public async Task Put_ByAnInternalCaller_StampsTheCallersSystemUserAsTheModifierPerson()
    {
        var response = await PutAsync(new { description = "Corrected" });

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        _updates.Should().ContainSingle().Subject.ModifiedByPersonId.Should().Be(StatedCaller.SystemUserId);
    }

    [Fact]
    public async Task Put_WhoseBodyNamesAnotherModifierPerson_StampsTheCallerNotTheBody()
    {
        var someoneElse = Guid.Parse("3677cccc-0000-4000-8000-0000000000f6");

        var response = await PutAsync(new { description = "Corrected", modifiedByPersonId = someoneElse });

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        _updates.Should().ContainSingle().Subject.ModifiedByPersonId.Should().Be(StatedCaller.SystemUserId)
            .And.NotBe(someoneElse, "a client never chooses who modified a document");
    }
}

/// <summary>The shared write shapes, and the resolution that decides whether anything is written at all.</summary>
public sealed class DocumentModifierPersonWriteShapeTests
{
    private static readonly Guid Person = Guid.Parse("3677dddd-0000-4000-8000-0000000000a7");

    [Fact]
    public void Stamp_AKnownPerson_WritesASystemUserLookup()
    {
        var entity = new Entity("sprk_document", Guid.NewGuid());

        DocumentModifierPersonColumn.StampIfKnown(entity, Person);

        entity[DocumentModifierPersonColumn.LogicalName].Should().Be(new EntityReference("systemuser", Person));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StampAndBind_NoPerson_WriteNothing(bool empty)
    {
        Guid? none = empty ? Guid.Empty : null;
        var entity = new Entity("sprk_document", Guid.NewGuid());
        var payload = new Dictionary<string, object?>();

        DocumentModifierPersonColumn.StampIfKnown(entity, none);
        DocumentModifierPersonColumn.BindIfKnown(payload, none);

        entity.Attributes.Should().BeEmpty("a writer that cannot name the person records nobody, never the application user");
        payload.Should().BeEmpty();
    }

    [Fact]
    public void Bind_AKnownPerson_BindsTheNavigationProperty()
    {
        var payload = new Dictionary<string, object?>();

        DocumentModifierPersonColumn.BindIfKnown(payload, Person);

        payload.Should().ContainKey("sprk_ModifiedByPerson@odata.bind")
            .WhoseValue.Should().Be($"/systemusers({Person:D})");
    }

    [Fact]
    public async Task Resolve_AResolvedCaller_ReturnsTheirSystemUser()
    {
        var resolver = Resolver(CallerSystemUserResolution.Resolved(Person.ToString("D")));

        (await DocumentModifierPerson.ResolveAsync(resolver, new ClaimsPrincipal(), NullLogger.Instance, CancellationToken.None))
            .Should().Be(Person);
    }

    [Fact]
    public async Task Resolve_AnUnresolvedCaller_ReturnsNobody()
    {
        var resolver = Resolver(CallerSystemUserResolution.Unresolved("no-matching-systemuser"));

        (await DocumentModifierPerson.ResolveAsync(resolver, new ClaimsPrincipal(), NullLogger.Instance, CancellationToken.None))
            .Should().BeNull("the change is written, and records no modifier person");
    }

    [Fact]
    public async Task Resolve_AFaultingLookup_ReturnsNobody_AndDoesNotFailTheChange()
    {
        var resolver = new Mock<ICallerSystemUserResolver>();
        resolver.Setup(r => r.ResolveAsync(It.IsAny<ClaimsPrincipal?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("dataverse down"));

        (await DocumentModifierPerson.ResolveAsync(resolver.Object, new ClaimsPrincipal(), NullLogger.Instance, CancellationToken.None))
            .Should().BeNull();
    }

    [Fact]
    public async Task Resolve_ACancelledRequest_Propagates()
    {
        var resolver = new Mock<ICallerSystemUserResolver>();
        resolver.Setup(r => r.ResolveAsync(It.IsAny<ClaimsPrincipal?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new OperationCanceledException());

        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var act = () => DocumentModifierPerson.ResolveAsync(resolver.Object, new ClaimsPrincipal(), NullLogger.Instance, cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    private static ICallerSystemUserResolver Resolver(CallerSystemUserResolution answer)
    {
        var resolver = new Mock<ICallerSystemUserResolver>();
        resolver.Setup(r => r.ResolveAsync(It.IsAny<ClaimsPrincipal?>(), It.IsAny<CancellationToken>())).ReturnsAsync(answer);
        return resolver.Object;
    }
}

/// <summary>The Office save: the follow-up write of a new document and a new version of an existing one are a person's changes.</summary>
public sealed class OfficeSaveModifiedByPersonTests
{
    private const string DriveId = "drive-1";
    private const string ItemId = "item-2";
    private const string FileName = "draft.docx";
    private static readonly Guid Person = Guid.Parse("3677eeee-0000-4000-8000-0000000000b8");

    private static (OfficeDocumentPersistence Sut, List<UpdateDocumentRequest> Updates) Persistence()
    {
        var updates = new List<UpdateDocumentRequest>();
        var docs = new Mock<IDocumentDataverseService>();
        docs.Setup(d => d.CreateDocumentAsync(It.IsAny<CreateDocumentRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Guid.NewGuid().ToString());
        docs.Setup(d => d.UpdateDocumentAsync(It.IsAny<string>(), It.IsAny<UpdateDocumentRequest>(), It.IsAny<CancellationToken>()))
            .Callback<string, UpdateDocumentRequest, CancellationToken>((_, u, _) => updates.Add(u))
            .Returns(Task.CompletedTask);
        var detector = new Mock<ContentDedupDetector>(MockBehavior.Loose, null!, null!, null!, NullLogger<ContentDedupDetector>.Instance);
        detector.Setup(d => d.ResolveContentIdentityAsync(DriveId, ItemId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(((string?)"hash-1", (Guid?)null));
        var generic = new Mock<IGenericEntityService>();
        generic.Setup(g => g.RetrieveByAlternateKeyAsync(
                "sprk_document", It.IsAny<KeyAttributeCollection>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Entity sprk_document not found with provided alternate key values"));
        var sut = new OfficeDocumentPersistence(
            docs.Object, detector.Object, NullLogger<OfficeDocumentPersistence>.Instance,
            Mock.Of<ICommunicationDataverseService>(), generic.Object);
        return (sut, updates);
    }

    private static SaveRequest DocumentSave() => new()
    {
        ContentType = SaveContentType.Document,
        Document = new DocumentMetadata { FileName = FileName, Title = "Draft" },
    };

    [Fact]
    public async Task NewDocumentSave_ForAPerson_StampsThatPersonOnTheFollowUpWrite()
    {
        var (sut, updates) = Persistence();

        await sut.CreateDocumentWithSpePointersAsync(
            DocumentSave(), DriveId, ItemId, "https://spe/web", FileName, "Draft", 4096, "11111111-1111-1111-1111-111111111111",
            CancellationToken.None, owningTeamId: RecordOwnershipResolverDouble.DefaultTeamId, createdByPersonId: Person);

        updates.Should().ContainSingle().Which.ModifiedByPersonId.Should().Be(Person);
    }

    [Fact]
    public async Task NewDocumentSave_ForNobody_StampsNobody()
    {
        var (sut, updates) = Persistence();

        await sut.CreateDocumentWithSpePointersAsync(
            DocumentSave(), DriveId, ItemId, "https://spe/web", FileName, "Draft", 4096, "11111111-1111-1111-1111-111111111111",
            CancellationToken.None, owningTeamId: RecordOwnershipResolverDouble.DefaultTeamId);

        updates.Should().ContainSingle().Which.ModifiedByPersonId.Should().BeNull();
    }

    [Fact]
    public async Task NewVersionSave_ForAPerson_StampsThatPersonOnTheVersionWrite()
    {
        var (sut, updates) = Persistence();
        var target = new OfficeDocumentPersistence.VersionTarget(Guid.NewGuid(), DriveId, ItemId, FileName);

        var refreshed = await sut.RecordNewVersionAsync(target, FileName, "https://spe/web", 2048, CancellationToken.None, modifiedByPersonId: Person);

        refreshed.Should().BeTrue();
        updates.Should().ContainSingle().Which.ModifiedByPersonId.Should().Be(Person);
    }

    [Fact]
    public async Task NewVersionSave_ForNobody_StampsNobody()
    {
        var (sut, updates) = Persistence();
        var target = new OfficeDocumentPersistence.VersionTarget(Guid.NewGuid(), DriveId, ItemId, FileName);

        await sut.RecordNewVersionAsync(target, FileName, "https://spe/web", 2048, CancellationToken.None);

        updates.Should().ContainSingle().Which.ModifiedByPersonId.Should().BeNull();
    }
}

/// <summary>A SYSTEM write stamps nobody: the RAG indexing job's tracking write is not a change a person made.</summary>
public sealed class SystemWriteModifiedByPersonTests
{
    [Fact]
    public async Task RagIndexingJob_TrackingWrite_StampsNoModifierPerson()
    {
        var files = new Mock<IFileIndexingService>();
        files.Setup(f => f.IndexFileAppOnlyAsync(It.IsAny<FileIndexRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(FileIndexingResult.Succeeded(chunksIndexed: 5, duration: TimeSpan.FromSeconds(1)));
        var idempotency = new Mock<IIdempotencyService>();
        idempotency.Setup(i => i.IsEventProcessedAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(false);
        idempotency.Setup(i => i.TryAcquireProcessingLockAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        idempotency.Setup(i => i.MarkEventAsProcessedAsync(It.IsAny<string>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        idempotency.Setup(i => i.ReleaseProcessingLockAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        var names = new Mock<ISearchIndexNameResolver>();
        names.Setup(n => n.GetDefaultIndexName()).Returns("spaarke-files-index");
        UpdateDocumentRequest? written = null;
        var dataverse = new Mock<IDataverseService>();
        dataverse.Setup(d => d.UpdateDocumentAsync(It.IsAny<string>(), It.IsAny<UpdateDocumentRequest>(), It.IsAny<CancellationToken>()))
            .Callback<string, UpdateDocumentRequest, CancellationToken>((_, r, _) => written = r)
            .Returns(Task.CompletedTask);
        var handler = new RagIndexingJobHandler(
            files.Object, idempotency.Object, dataverse.Object, names.Object,
            TestDocumentIndexParentResolver.Over(dataverse.Object), new RagTelemetry(), new Sprk.Bff.Api.Services.NotificationService(Moq.Mock.Of<Spaarke.Dataverse.IGenericEntityService>(), Microsoft.Extensions.Logging.Abstractions.NullLogger<Sprk.Bff.Api.Services.NotificationService>.Instance), NullLogger<RagIndexingJobHandler>.Instance, TestMigrationGuard.Native());
        var payload = new RagIndexingJobPayload
        {
            TenantId = "tenant-abc",
            DriveId = "drive-001",
            ItemId = "item-001",
            FileName = "contract.pdf",
            DocumentId = "doc-001",
            Source = "UnitTest",
            EnqueuedAt = DateTimeOffset.UtcNow,
        };
        var job = new JobContract
        {
            JobId = Guid.NewGuid(),
            JobType = RagIndexingJobHandler.JobTypeName,
            SubjectId = "doc-001",
            CorrelationId = Guid.NewGuid().ToString(),
            IdempotencyKey = string.Empty,
            Attempt = 1,
            MaxAttempts = 3,
            Payload = JsonDocument.Parse(JsonSerializer.Serialize(payload)),
        };

        var result = await handler.ProcessAsync(job, CancellationToken.None);

        result.Status.Should().Be(JobStatus.Completed);
        written.Should().NotBeNull("the handler records the index completion");
        written!.SearchIndexCompletedOn.Should().NotBeNull();
        written.ModifiedByPersonId.Should().BeNull("an indexing stamp is not a change a person made; the last person's stamp stays");
    }
}

/// <summary>
/// Check-in binds the person; discard and heartbeat do not. The service is real, over a hand-written Dataverse Web API wire that
/// records what is PATCHed.
/// </summary>
public sealed class CheckInModifiedByPersonTests
{
    private const string NavigationBind = "sprk_ModifiedByPerson@odata.bind";
    private static readonly Guid DocumentId = Guid.Parse("3677ffff-0000-4000-8000-0000000000c1");
    private static readonly Guid VersionId = Guid.Parse("3677ffff-0000-4000-8000-0000000000c2");
    private static readonly Guid UserId = Guid.Parse("3677ffff-0000-4000-8000-0000000000c3");
    private static readonly Guid Oid = Guid.Parse("3677ffff-0000-4000-8000-0000000000c4");

    private static ClaimsPrincipal Caller() =>
        new(new ClaimsIdentity([new Claim("oid", Oid.ToString("D")), new Claim("name", "Cy Checker")], "test"));

    private static (DocumentCheckoutService Sut, Wire Wire) Service(bool userResolves = true)
    {
        var wire = new Wire(userResolves);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Dataverse:ServiceUrl"] = "https://org.crm.dynamics.com" })
            .Build();
        var sut = new DocumentCheckoutService(
            new HttpClient(wire), null!, configuration, new StaticCredential(), new RecordOwnershipResolverDouble(),
            NullLogger<DocumentCheckoutService>.Instance, TestRecordContainerResolver.ForBusinessUnitContainers());
        return (sut, wire);
    }

    [Fact]
    public async Task CheckIn_BindsTheCheckingInUserAsTheModifierPerson_OnTheDocumentPatch()
    {
        var (sut, wire) = Service();

        var result = await sut.CheckInAsync(DocumentId, "comment", Caller(), "corr", CancellationToken.None);

        result.Should().BeOfType<SuccessCheckInResult>();
        var patch = wire.DocumentPatches.Should().ContainSingle().Subject;
        patch.Should().ContainKey(NavigationBind).WhoseValue.GetString().Should().Be($"/systemusers({UserId:D})");
        patch.Should().ContainKey("sprk_CheckedInBy@odata.bind");
    }

    [Fact]
    public async Task Discard_DoesNotBindAModifierPerson()
    {
        var (sut, wire) = Service();

        var result = await sut.DiscardAsync(DocumentId, Caller(), "corr", CancellationToken.None);

        result.Should().BeOfType<SuccessDiscardResult>();
        wire.DocumentPatches.Should().ContainSingle().Which.Should().NotContainKey(NavigationBind,
            "a discard is not a change to the document's content");
    }

    private sealed class StaticCredential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            new("token", DateTimeOffset.UtcNow.AddHours(1));

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            new(GetToken(requestContext, cancellationToken));
    }

    /// <summary>The Dataverse Web API: the caller's systemuser row, a checked-out document, and the PATCHes it records.</summary>
    private sealed class Wire(bool userResolves) : HttpMessageHandler
    {
        public List<Dictionary<string, JsonElement>> DocumentPatches { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = Uri.UnescapeDataString(request.RequestUri!.PathAndQuery);
            if (request.Method == HttpMethod.Get && path.Contains("systemusers?"))
            {
                return Json(userResolves ? $"{{\"value\":[{{\"systemuserid\":\"{UserId}\"}}]}}" : "{\"value\":[]}");
            }

            if (request.Method == HttpMethod.Get && path.Contains($"sprk_documents({DocumentId})"))
            {
                return Json(
                    $"{{\"sprk_documentid\":\"{DocumentId}\",\"sprk_documentname\":\"Doc\",\"_sprk_checkedoutby_value\":\"{UserId}\"," +
                    $"\"sprk_checkedoutdate\":\"2026-12-01T00:00:00Z\",\"_sprk_currentversionid_value\":\"{VersionId}\",\"versionnumber\":3}}");
            }

            if (request.Method == HttpMethod.Patch && path.Contains($"sprk_documents({DocumentId})"))
            {
                var body = await request.Content!.ReadAsStringAsync(cancellationToken);
                var patch = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(body)!;
                // The check-in/discard clear PATCH, not the heartbeat's.
                if (patch.ContainsKey("sprk_checkedoutdate"))
                {
                    DocumentPatches.Add(patch);
                }

                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            // The file version PATCH and the checked-out-by $ref DELETE.
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }

        private static HttpResponseMessage Json(string body) =>
            new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }
}
