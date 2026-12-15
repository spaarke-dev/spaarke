// Regression anchor for GitHub issue #3655. Two code paths wrote the records index with two document models: the scheduled
// RecordSyncJob (RecordSearchDocument, with privilege_group_ids) and the admin re-sync DataverseIndexSyncService (SearchIndexDocument,
// without it, with its own column list per record type). A row the admin re-sync wrote lost privilege_group_ids, and the two lists of
// columns drifted (the admin list named columns the job's list does not). The admin re-sync now reads the job's record-type catalogue,
// maps with RecordSyncJob.MapToSearchDocument and uploads through RecordSyncJob.WriteBatchAsync.
//
// Both services are real. Dataverse is an in-memory Web API and the records index is the real Azure SDK client over an in-memory
// transport that keeps the documents each write puts on the wire — hand-rolled handlers, never Mock<HttpMessageHandler>.

using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Azure;
using Azure.Core;
using Azure.Core.Pipeline;
using Azure.Search.Documents;
using Azure.Search.Documents.Indexes;
using FluentAssertions;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Onboarding;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.RecordMatching;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

public sealed class Issue3655_RecordsIndexOneWriterTests
{
    private const string Tenant = "a221a95e-6abc-4434-aecc-e48338a1b2f2";
    private const string SearchEndpoint = "https://test-search.search.windows.net";
    private const string DataverseUrl = "https://spaarkedev1.crm.dynamics.com";
    private static readonly Guid RecordId = Guid.Parse("36550000-0000-4000-8000-000000000001");

    /// <summary>The record types the scheduled job syncs: every one must come out the same from the admin re-sync.</summary>
    public static TheoryData<string> RecordTypes()
    {
        var types = new TheoryData<string>();
        foreach (var entity in RecordSyncJob.Entities)
        {
            types.Add(entity.EntityLogicalName);
        }

        return types;
    }

    // ── the contract ────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(RecordTypes))]
    public async Task OneRecord_EveryPath_WritesTheSameDocument(string recordType)
    {
        var entity = Entity(recordType);
        var writes = await WriteThroughEveryPathAsync(entity, FullRecord(entity));

        var job = writes.JobSync.Should().ContainSingle().Subject;
        foreach (var (path, documents) in writes.AdminPaths)
        {
            var document = documents.Should().ContainSingle($"the admin {path} writes the one record").Subject;
            PropertyNames(document).Should().BeEquivalentTo(PropertyNames(job), $"the admin {path} and the job emit the same field names");
            JsonNode.DeepEquals(document, job).Should().BeTrue($"the admin {path} and the job emit the same document: {document.ToJsonString()} vs {job.ToJsonString()}");
        }

        PropertyNames(job).Should().Contain("privilege_group_ids").And.Contain("tenantId").And.Contain("matterTypeId");
        job["tenantId"]!.GetValue<string>().Should().Be(Tenant, "both paths write the AzureAd tenant as tenantId");
        job["privilege_group_ids"]!.AsArray().Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(RecordTypes))]
    public async Task OneRecord_EveryPath_WritesOnlyFieldsTheIndexSchemaDeclares(string recordType)
    {
        var entity = Entity(recordType);
        var writes = await WriteThroughEveryPathAsync(entity, FullRecord(entity));

        var schemaFields = IndexSchemaFieldNames();
        foreach (var document in writes.JobSync.Concat(writes.AdminPaths.SelectMany(p => p.Value)))
        {
            PropertyNames(document).Should().BeSubsetOf(schemaFields, "a field the index does not declare fails the whole write with a 400");
        }

        // Everything the index holds except the vector (no writer fills it) is written, so no path can drop a field again.
        PropertyNames(writes.JobSync[0]).Should().BeEquivalentTo(schemaFields.Where(f => f != "contentVector"));
    }

    // ── negative: a record with nothing to say maps, identically on every path ──────────────────────────────────────

    [Theory]
    [MemberData(nameof(RecordTypes))]
    public async Task OneRecordWithEmptyNameDescriptionAndReference_EveryPath_MapsWithoutExceptionAndIdentically(string recordType)
    {
        var entity = Entity(recordType);
        var writes = await WriteThroughEveryPathAsync(entity, EmptyRecord(entity));

        var job = writes.JobSync.Should().ContainSingle().Subject;
        job["recordName"]!.GetValue<string>().Should().BeEmpty();
        job["recordDescription"]!.GetValue<string>().Should().BeEmpty();
        job["keywords"]!.GetValue<string>().Should().BeEmpty();
        job["referenceNumbers"]!.AsArray().Should().BeEmpty();
        PropertyNames(job).Should().NotContain("matterTypeId", "a record with no matter type leaves the field off the wire, as before");

        foreach (var (path, documents) in writes.AdminPaths)
        {
            var document = documents.Should().ContainSingle($"the admin {path} writes the empty record too").Subject;
            JsonNode.DeepEquals(document, job).Should().BeTrue($"the admin {path} and the job emit the same document: {document.ToJsonString()} vs {job.ToJsonString()}");
        }
    }

    // ── one catalogue, one Dataverse root ───────────────────────────────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(RecordTypes))]
    public async Task AdminSync_ReadsTheJobsColumnsOfTheRecordTypeFromTheVersionedWebApi(string recordType)
    {
        var entity = Entity(recordType);
        var dataverse = new InMemoryDataverse(FullRecord(entity));
        var service = AdminService(dataverse, new CapturingIndex());

        await service.BulkSyncAsync([recordType]);

        dataverse.Requests.Should().ContainSingle();
        dataverse.Requests[0].AbsolutePath.Should().Be($"/api/data/v9.2/{entity.EntitySetName}", "an unversioned /api/data/{set} is not the Web API root");
        Uri.UnescapeDataString(dataverse.Requests[0].Query).Should().Contain($"$select={entity.SelectFields}", "the admin re-sync reads the columns the job reads");
    }

    [Fact]
    public async Task AdminSync_OfARecordTypeTheJobDoesNotSync_ReportsItAndWritesNothing()
    {
        var index = new CapturingIndex();
        var service = AdminService(new InMemoryDataverse(new JsonObject()), index);

        var result = await service.BulkSyncAsync(["sprk_event"]);

        result.Success.Should().BeFalse();
        result.Errors.Should().ContainSingle().Which.Should().Be("Unsupported entity type: sprk_event");
        index.Documents.Should().BeEmpty();
    }

    // ── task 042: organizations and people, on every path ───────────────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(RecordTypes))]
    public async Task OneRecordWithPartyLookups_EveryPath_WritesTheNamesTheCatalogueSays(string recordType)
    {
        var entity = Entity(recordType);
        var writes = await WriteThroughEveryPathAsync(entity, FullRecord(entity));

        var expectedOrganizations = (entity.OrganizationLookups ?? []).Select(LookupName).ToArray();
        var expectedPeople = (entity.PersonLookups ?? []).Select(LookupName).ToArray();

        // The admin paths are compared to the job document by the contract test above; the in-memory Dataverse answers the formatted
        // values only to a request that asks for them, so an admin path without the Prefer header would write empty lists here.
        foreach (var document in writes.JobSync.Concat(writes.AdminPaths.SelectMany(p => p.Value)))
        {
            document["organizations"]!.AsArray().Select(n => n!.GetValue<string>()).Should().Equal(expectedOrganizations);
            document["people"]!.AsArray().Select(n => n!.GetValue<string>()).Should().Equal(expectedPeople);
        }
    }

    [Theory]
    [InlineData("sprk_matter")]
    [InlineData("sprk_project")]
    public async Task OneRecord_OnAMatterOrProject_EveryPathFillsTenPartyNames(string recordType)
    {
        var entity = Entity(recordType);
        var writes = await WriteThroughEveryPathAsync(entity, FullRecord(entity));

        var job = writes.JobSync.Single();
        job["people"]!.AsArray().Should().HaveCount(6);
        job["organizations"]!.AsArray().Should().HaveCount(4);
    }

    [Theory]
    [InlineData("bulk sync")]
    [InlineData("incremental sync")]
    [InlineData("single-record sync")]
    public async Task AdminSync_EveryRead_SendsThePreferHeaderThatReturnsLookupNames(string path)
    {
        var entity = Entity("sprk_matter");
        var dataverse = new InMemoryDataverse(FullRecord(entity));
        var index = new CapturingIndex();
        var service = AdminService(dataverse, index);

        switch (path)
        {
            case "bulk sync":
                await service.BulkSyncAsync([entity.EntityLogicalName]);
                break;
            case "incremental sync":
                await service.IncrementalSyncAsync(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), [entity.EntityLogicalName]);
                break;
            default:
                await service.SyncRecordAsync(entity.EntityLogicalName, RecordId);
                break;
        }

        dataverse.Requests.Should().ContainSingle();
        dataverse.PreferValues.Should().ContainSingle().Which.Should().Contain("odata.include-annotations=OData.Community.Display.V1.FormattedValue");
        index.Documents.Should().ContainSingle().Which["organizations"]!.AsArray().Should().NotBeEmpty("a MergeOrUpload must not wipe the names the job wrote");
    }

    [Theory]
    [InlineData("sprk_matter")]
    [InlineData("sprk_project")]
    [InlineData("sprk_invoice")]
    [InlineData("contact")]
    [InlineData("account")]
    public async Task JobSync_OnePageOfRecords_IsOneRequest_ThatSelectsTheLookupColumnsAndAsksForFormattedValues(string recordType)
    {
        var entity = Entity(recordType);
        var dataverse = new InMemoryDataverse(FullRecord(entity));
        for (var i = 0; i < 2; i++)
        {
            var extra = FullRecord(entity);
            extra[entity.IdField] = Guid.NewGuid().ToString();
            dataverse.ExtraRecords.Add(extra);
        }
        var index = new CapturingIndex();

        var synced = await new IndexedRecordSyncJob(index, dataverse).SyncEntityAsync(entity, CancellationToken.None);

        synced.Should().Be(3);
        dataverse.Requests.Should().ContainSingle("one request per page: the lookup names ride on it, there is no per-record request and no expand");
        var query = Uri.UnescapeDataString(dataverse.Requests[0].Query);
        query.Should().Contain($"$select={entity.SelectFields}").And.Contain("$top=200").And.NotContain("$expand");
        foreach (var column in (entity.PersonLookups ?? []).Concat(entity.OrganizationLookups ?? []))
        {
            query.Should().Contain(column);
        }

        dataverse.PreferValues.Should().ContainSingle().Which
            .Should().Contain("odata.include-annotations=OData.Community.Display.V1.FormattedValue").And.Contain("odata.maxpagesize=200");
    }

    // ── MigrationGuard (data onboarding task 016, owner decision E-5): the admin re-sync writes the same index as the job ─────────────

    private static readonly Guid UnreleasedBatch = Guid.Parse("01600000-0000-4000-8000-0000000e5101");
    private static readonly Guid ReleasedBatch = Guid.Parse("01600000-0000-4000-8000-0000000e5102");
    private static readonly Guid UnreadableBatch = Guid.Parse("01600000-0000-4000-8000-0000000e5103");
    private static readonly Guid UnreleasedRecord = RecordId;
    private static readonly Guid ReleasedRecord = Guid.Parse("36550000-0000-4000-8000-000000000002");
    private static readonly Guid UnreadableRecord = Guid.Parse("36550000-0000-4000-8000-000000000003");

    /// <summary>A guard over a Dataverse where <paramref name="matterColumns"/> are the guard columns <c>sprk_matter</c> has.</summary>
    private static MigrationGuard GuardOver(params string[] matterColumns)
    {
        var entities = new Mock<IGenericEntityService>();
        entities.WithBatch(UnreleasedBatch, ImportBatchStatus.Loaded);
        entities.WithBatch(ReleasedBatch, ImportBatchStatus.Released);
        entities
            .Setup(e => e.RetrieveAsync(ImportBatchStore.EntityName, UnreadableBatch, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("dataverse is slow"));
        entities.WithColumns("sprk_matter", matterColumns);
        return TestMigrationGuard.Over(entities.Object);
    }

    /// <summary>The matter of <paramref name="recordId"/>, in <paramref name="batch"/> (none for a native record).</summary>
    private static JsonObject MatterOf(Guid recordId, Guid? batch)
    {
        var record = FullRecord(Entity("sprk_matter"));
        record["sprk_matterid"] = recordId.ToString();
        if (batch is { } id)
        {
            record["_sprk_importbatch_value"] = id.ToString();
        }

        return record;
    }

    private static InMemoryDataverse MattersOf(params (Guid Id, Guid? Batch)[] matters)
    {
        var dataverse = new InMemoryDataverse(MatterOf(matters[0].Id, matters[0].Batch));
        dataverse.ExtraRecords.AddRange(matters.Skip(1).Select(m => MatterOf(m.Id, m.Batch)));
        return dataverse;
    }

    private static string[] IndexedMatterIds(CapturingIndex index) =>
        [.. index.Documents.Select(d => d["dataverseRecordId"]!.GetValue<string>())];

    [Fact]
    public async Task BulkSync_SkipsARecordOfAnUnreleasedBatch_AndIndexesAReleasedOne()
    {
        var dataverse = MattersOf((UnreleasedRecord, UnreleasedBatch), (ReleasedRecord, ReleasedBatch));
        var index = new CapturingIndex();

        var result = await AdminService(dataverse, index, GuardOver("sprk_importbatch")).BulkSyncAsync(["sprk_matter"]);

        result.Success.Should().BeTrue();
        result.RecordsIndexed.Should().Be(1);
        IndexedMatterIds(index).Should().Equal(ReleasedRecord.ToString());
        Uri.UnescapeDataString(dataverse.Requests.Single().Query).Should().Contain("_sprk_importbatch_value", "the batch is read with the record");
    }

    [Fact]
    public async Task IncrementalSync_SkipsARecordOfAnUnreleasedBatch_AndIndexesAReleasedOne()
    {
        var dataverse = MattersOf((UnreleasedRecord, UnreleasedBatch), (ReleasedRecord, ReleasedBatch));
        var index = new CapturingIndex();

        var result = await AdminService(dataverse, index, GuardOver("sprk_importbatch"))
            .IncrementalSyncAsync(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), ["sprk_matter"]);

        result.Success.Should().BeTrue();
        IndexedMatterIds(index).Should().Equal(ReleasedRecord.ToString());
    }

    [Fact]
    public async Task BulkSync_ARecordWhoseBatchStatusCannotBeRead_IsNotIndexed_FailClosed()
    {
        var dataverse = MattersOf((UnreadableRecord, UnreadableBatch), (ReleasedRecord, ReleasedBatch), (Guid.NewGuid(), null));
        var index = new CapturingIndex();

        await AdminService(dataverse, index, GuardOver("sprk_importbatch")).BulkSyncAsync(["sprk_matter"]);

        IndexedMatterIds(index).Should().HaveCount(2).And.NotContain(UnreadableRecord.ToString());
    }

    [Fact]
    public async Task SingleRecordSync_OfARecordOfAnUnreleasedBatch_IsSkipped_AndLoggedWithItsIdAndTheReasonCode()
    {
        var index = new CapturingIndex();
        var logger = new CapturingLogger();

        await AdminService(MattersOf((UnreleasedRecord, UnreleasedBatch)), index, GuardOver("sprk_importbatch"), logger)
            .SyncRecordAsync("sprk_matter", UnreleasedRecord);

        index.Documents.Should().BeEmpty();
        logger.Messages.Should().Contain(m => m.Contains(UnreleasedRecord.ToString()) && m.Contains(MigrationGuard.ReasonUnreleasedBatch));
    }

    [Fact]
    public async Task SingleRecordSync_OfARecordOfAReleasedBatch_IsIndexed()
    {
        var index = new CapturingIndex();

        await AdminService(MattersOf((ReleasedRecord, ReleasedBatch)), index, GuardOver("sprk_importbatch"))
            .SyncRecordAsync("sprk_matter", ReleasedRecord);

        IndexedMatterIds(index).Should().Equal(ReleasedRecord.ToString());
    }

    [Fact]
    public async Task AdminSync_WhereTheBatchLookupIsAbsent_DoesNotSelectIt_AndIndexesEveryRecord()
    {
        var dataverse = MattersOf((UnreleasedRecord, null), (ReleasedRecord, null)); // task 012 not applied: no record carries the lookup
        var index = new CapturingIndex();

        await AdminService(dataverse, index, GuardOver()).BulkSyncAsync(["sprk_matter"]);

        IndexedMatterIds(index).Should().HaveCount(2);
        Uri.UnescapeDataString(dataverse.Requests.Single().Query).Should().NotContain("_sprk_importbatch_value",
            "selecting a column the table lacks fails the whole page");
    }

    private sealed class CapturingLogger : ILogger<DataverseIndexSyncService>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Messages.Add(formatter(state, exception));
    }

    // ── the paths, run ──────────────────────────────────────────────────────────────────────────────────────────────

    private sealed record Writes(List<JsonObject> JobSync, Dictionary<string, List<JsonObject>> AdminPaths);

    private static async Task<Writes> WriteThroughEveryPathAsync(EntityConfig entity, JsonObject record)
    {
        var jobIndex = new CapturingIndex();
        await new IndexedRecordSyncJob(jobIndex, new InMemoryDataverse(record)).SyncEntityAsync(entity, CancellationToken.None);

        var admin = new Dictionary<string, List<JsonObject>>();
        foreach (var path in new[] { "bulk sync", "incremental sync", "single-record sync" })
        {
            var index = new CapturingIndex();
            var service = AdminService(new InMemoryDataverse(record), index);
            switch (path)
            {
                case "bulk sync":
                    (await service.BulkSyncAsync([entity.EntityLogicalName])).Success.Should().BeTrue();
                    break;
                case "incremental sync":
                    (await service.IncrementalSyncAsync(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), [entity.EntityLogicalName])).Success.Should().BeTrue();
                    break;
                default:
                    await service.SyncRecordAsync(entity.EntityLogicalName, RecordId);
                    break;
            }

            admin[path] = index.Documents;
        }

        return new Writes(jobIndex.Documents, admin);
    }

    private static DataverseIndexSyncService AdminService(
        InMemoryDataverse dataverse, CapturingIndex index, MigrationGuard? guard = null, ILogger<DataverseIndexSyncService>? logger = null) => new(
        new HttpClient(dataverse, disposeHandler: false),
        new DocumentIntelligenceOptions { AiSearchEndpoint = SearchEndpoint, AiSearchKey = "test-key", AiSearchIndexName = "spaarke-records-index" },
        Configuration(),
        new StaticTokenCredential(),
        logger ?? NullLogger<DataverseIndexSyncService>.Instance,
        guard ?? TestMigrationGuard.Native(),
        (SearchClientOver(index), new SearchIndexClient(new Uri(SearchEndpoint), new AzureKeyCredential("test-key"))));

    private static IConfiguration Configuration() => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["AzureAd:TenantId"] = Tenant, ["Dataverse:ServiceUrl"] = DataverseUrl })
        .Build();

    private static SearchClient SearchClientOver(CapturingIndex index) => new(
        new Uri(SearchEndpoint),
        "spaarke-records-index",
        new AzureKeyCredential("test-key"),
        new SearchClientOptions { Transport = new HttpClientTransport(new HttpClient(index)), Retry = { MaxRetries = 0 } });

    // ── records ─────────────────────────────────────────────────────────────────────────────────────────────────────

    private static EntityConfig Entity(string recordType) => RecordSyncJob.Entities.Single(e => e.EntityLogicalName == recordType);

    private static JsonObject FullRecord(EntityConfig entity)
    {
        var record = new JsonObject
        {
            [entity.IdField] = RecordId.ToString(),
            [entity.NameField] = $"{entity.EntityLogicalName} name",
            ["modifiedon"] = "2026-11-01T10:00:00Z",
            ["_sprk_mattertype_value"] = "3165E000-0000-4000-8000-0000000000A1",
        };
        if (entity.DescriptionField is not null) record[entity.DescriptionField] = "A description";
        if (entity.ReferenceField is not null) record[entity.ReferenceField] = "REF-3655";

        // Party lookups (task 042): the id and the formatted-value annotation Dataverse adds when the request asks for it.
        foreach (var column in (entity.PersonLookups ?? []).Concat(entity.OrganizationLookups ?? []))
        {
            record[column] = Guid.NewGuid().ToString();
            record[column + FormattedValueSuffix] = LookupName(column);
        }

        return record;
    }

    private const string FormattedValueSuffix = "@OData.Community.Display.V1.FormattedValue";

    private static string LookupName(string column) => $"Name of {column}";

    private static JsonObject EmptyRecord(EntityConfig entity)
    {
        // Dataverse answers an empty column as null; an empty string is the other shape a column can take.
        var record = new JsonObject
        {
            [entity.IdField] = RecordId.ToString(),
            [entity.NameField] = null,
            ["modifiedon"] = "2026-11-01T10:00:00Z",
        };
        if (entity.DescriptionField is not null) record[entity.DescriptionField] = string.Empty;
        if (entity.ReferenceField is not null) record[entity.ReferenceField] = null;
        return record;
    }

    private static List<string> PropertyNames(JsonObject document) => document.Select(p => p.Key).ToList();

    private static HashSet<string> IndexSchemaFieldNames()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "infrastructure", "ai-search", "spaarke-records-index.json")))
        {
            dir = dir.Parent;
        }

        dir.Should().NotBeNull("the records index schema is the contract the documents follow");
        var schema = JsonNode.Parse(File.ReadAllText(Path.Combine(dir!.FullName, "infrastructure", "ai-search", "spaarke-records-index.json")))!;
        return schema["fields"]!.AsArray().Select(f => f!["name"]!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
    }

    // ── the job, pointed at the in-memory index ─────────────────────────────────────────────────────────────────────

    private sealed class IndexedRecordSyncJob(CapturingIndex index, InMemoryDataverse dataverse)
        : RecordSyncJob(
            new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions())),
            new DataverseClients(dataverse),
            Configuration(),
            Options.Create(new RecordSyncOptions { Enabled = true, AiSearchEndpoint = SearchEndpoint, DataverseEnvironmentUrl = DataverseUrl }),
            new StaticTokenCredential(),
            TimeProvider.System,
            NullLogger<RecordSyncJob>.Instance,
            TestMigrationGuard.Native())
    {
        protected override SearchClient BuildSearchClient() => SearchClientOver(index);
    }

    private sealed class StaticTokenCredential : TokenCredential
    {
        private static readonly AccessToken Token = new("dataverse-token-3655", DateTimeOffset.MaxValue);

        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) => Token;

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) => new(Token);
    }

    private sealed class DataverseClients(InMemoryDataverse dataverse) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(dataverse, disposeHandler: false);
    }

    /// <summary>
    /// The Dataverse Web API, in memory, holding one record: a read of an entity set answers with it, a read of <c>set(id)</c> answers
    /// with it too. Keeps the request URIs so a test can see where a read went.
    /// </summary>
    private sealed class InMemoryDataverse(JsonObject record) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];

        /// <summary>Records returned with the first one by a read of an entity set (one page).</summary>
        public List<JsonObject> ExtraRecords { get; } = [];

        /// <summary>The <c>Prefer</c> header of each request, joined; empty when the request sent none.</summary>
        public List<string> PreferValues { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            var prefer = request.Headers.TryGetValues("Prefer", out var values) ? string.Join(",", values) : string.Empty;
            PreferValues.Add(prefer);

            // Like Dataverse: the formatted-value annotations of lookups are answered only to a request that asks for them.
            var annotated = prefer.Contains("odata.include-annotations=OData.Community.Display.V1.FormattedValue", StringComparison.Ordinal);
            JsonObject Answer(JsonObject r)
            {
                var copy = r.DeepClone().AsObject();
                if (!annotated)
                {
                    foreach (var key in copy.Select(p => p.Key).Where(k => k.EndsWith(FormattedValueSuffix, StringComparison.Ordinal)).ToList())
                    {
                        copy.Remove(key);
                    }
                }

                return copy;
            }

            var segment = Uri.UnescapeDataString(request.RequestUri!.AbsolutePath.Split('/')[^1]);
            JsonNode body = segment.EndsWith(')')
                ? Answer(record)
                : new JsonObject { ["value"] = new JsonArray(new[] { record }.Concat(ExtraRecords).Select(r => (JsonNode)Answer(r)).ToArray()) };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") });
        }
    }

    /// <summary>
    /// The records index's write wire, in memory: keeps every document of every index batch as it was put on the wire (without the
    /// <c>@search.action</c> marker) and accepts it.
    /// </summary>
    private sealed class CapturingIndex : HttpMessageHandler
    {
        public List<JsonObject> Documents { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var keys = new JsonArray();
            if (request.Content is not null)
            {
                var root = JsonNode.Parse(await request.Content.ReadAsStringAsync(cancellationToken))!.AsObject();
                foreach (var action in root["value"]!.AsArray())
                {
                    var document = action!.AsObject();
                    document.Remove("@search.action");
                    Documents.Add(document.DeepClone().AsObject());
                    keys.Add(new JsonObject { ["key"] = document["id"]!.GetValue<string>(), ["status"] = true, ["statusCode"] = 200 });
                }
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(new JsonObject { ["value"] = keys }.ToJsonString(), Encoding.UTF8, "application/json"),
            };
        }
    }
}
