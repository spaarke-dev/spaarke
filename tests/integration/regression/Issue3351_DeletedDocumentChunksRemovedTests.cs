// Regression anchor for GitHub issue #3351. The document search indexes (the knowledge index and the discovery index) kept the chunks of
// documents deleted in Dataverse: the BFF's delete route removes only the row, and a delete made in the model-driven app reaches no BFF
// code. A search that reached such a chunk looked the document up, got "does not exist", logged it as a fault (the not-found test missed
// the real message) and returned a short page.
//
// Two changes are pinned here. (1) A document that no longer exists is an answer, not a fault: DataverseServiceClientImpl.IsRecordNotFound
// recognises the typed fault anywhere in the exception chain (and the real message, whatever its letter case). (2) The scheduled
// DeletedDocumentIndexSweepJob lists the document ids each index holds, reads every live sprk_document id, reads each missing id back, and
// only then deletes that document's chunks — from both indexes, in this tenant only — and removes nothing when Dataverse cannot be read,
// returns no documents, leaves out a document that still exists, or refuses a read-back.
//
// The job is real and runs through its scheduled-job entry point. Each index is the real Azure SDK SearchClient over an in-memory index
// transport (the ordered, paged listing; the per-document search; delete batches), one instance per index, and a query of any other shape
// is recorded in UnmatchedQueries and asserted empty. Dataverse is a small in-memory IGenericEntityService; hand-rolled handlers, never
// Mock<HttpMessageHandler>.

using System.Net;
using System.ServiceModel;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Azure;
using Azure.Core.Pipeline;
using Azure.Search.Documents;
using Azure.Search.Documents.Indexes;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Jobs;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

public sealed partial class Issue3351_DeletedDocumentChunksRemovedTests
{
    private const string Tenant = "a221a95e-6abc-4434-aecc-e48338a1b2f2";
    private const string OtherTenant = "0b5d7c1e-3351-4000-8000-00000000000f";
    private const string KnowledgeName = "spaarke-files-index";
    private const string DiscoveryName = "spaarke-discovery-index";

    private readonly InMemoryIndex _knowledge = new();
    private readonly InMemoryIndex _discovery = new();
    private readonly FakeDataverse _dataverse = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 29, 9, 0, 0, TimeSpan.Zero));
    private readonly ListLogger _logger = new();

    /// <summary>A document id that sorts by <paramref name="n"/> (ordinal order of the index's own ordering).</summary>
    private static Guid Doc(int n) => Guid.Parse($"{n:x8}-3351-4000-8000-000000000001");

    private DeletedDocumentIndexSweepJob CreateJob(
        bool discoveryRegistered = true,
        bool aiRegistered = true,
        string? tenant = Tenant,
        bool enabled = true)
    {
        var services = new ServiceCollection();
        services.AddSingleton(_dataverse.Service);
        services.AddSingleton<IOptions<AiSearchOptions>>(Options.Create(new AiSearchOptions()));

        if (aiRegistered)
        {
            var deployments = new Mock<IKnowledgeDeploymentService>();
            deployments.Setup(d => d.GetSearchClientAsync(Tenant, It.IsAny<CancellationToken>())).ReturnsAsync(_knowledge.Client(KnowledgeName));
            services.AddSingleton(deployments.Object);
        }

        if (discoveryRegistered)
        {
            var indexClient = new Mock<SearchIndexClient>();
            indexClient.Setup(c => c.GetSearchClient(DiscoveryName)).Returns(_discovery.Client(DiscoveryName));
            services.AddSingleton(indexClient.Object);
        }

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["AzureAd:TenantId"] = tenant })
            .Build();

        return new DeletedDocumentIndexSweepJob(
            services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            configuration,
            Mock.Of<IOptionsMonitor<DeletedDocumentIndexSweepOptions>>(o => o.CurrentValue == new DeletedDocumentIndexSweepOptions { Enabled = enabled }),
            _time,
            _logger);
    }

    private static JobRunContext Run() => new(Guid.NewGuid(), "corr-3351", JobRunTrigger.Scheduled, new Dictionary<string, object>());

    private async Task<JobRunResult> RunJobAsync(DeletedDocumentIndexSweepJob? job = null)
    {
        var result = await (job ?? CreateJob()).ExecuteAsync(Run(), CancellationToken.None);
        AssertOnlyKnownQueries();
        return result;
    }

    private void AssertOnlyKnownQueries()
    {
        _knowledge.UnmatchedQueries.Should().BeEmpty("every index query is the tenant's document-id listing or one document's chunks");
        _discovery.UnmatchedQueries.Should().BeEmpty("every index query is the tenant's document-id listing or one document's chunks");
    }

    private static int Count(JobRunResult result, string name) => JsonNode.Parse(result.ResultJson!)![name]!.GetValue<int>();

    private void SeedBoth(string chunkId, string? documentId, string tenant = Tenant)
    {
        _knowledge.Add(chunkId, tenant, documentId);
        _discovery.Add(chunkId, tenant, documentId);
    }

    // ── removal ─────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ExecuteAsync_ADocumentDeletedInDataverse_LosesItsChunksFromBothIndexesAndEveryOtherChunkStays()
    {
        var live = Doc(1);
        var deleted = Doc(2);
        var otherTenantDeleted = Doc(3);
        _dataverse.Live.Add(live);

        foreach (var index in new[] { _knowledge, _discovery })
        {
            index.Add("live-0", Tenant, live.ToString());
            index.Add("live-1", Tenant, live.ToString());
            index.Add("deleted-0", Tenant, deleted.ToString());
            index.Add("deleted-1", Tenant, deleted.ToString());
            index.Add("deleted-2", Tenant, deleted.ToString());
            index.Add("no-document", Tenant, null);
            index.Add("legacy", Tenant, "legacy-7");
            index.Add("other-tenant", OtherTenant, otherTenantDeleted.ToString());
        }

        var result = await RunJobAsync();

        result.Success.Should().BeTrue();
        result.ErrorMessage.Should().BeNull();
        foreach (var index in new[] { _knowledge, _discovery })
        {
            index.Rows.Keys.Should().BeEquivalentTo(
                ["live-0", "live-1", "no-document", "legacy", "other-tenant"],
                "the deleted document's chunks go; live chunks, chunks with no or a non-GUID document id and another tenant's chunk stay");
        }

        result.ProcessedItems.Should().Be(2, "one deleted document per index");
        Count(result, "documentsRemoved").Should().Be(2);
        Count(result, "chunksRemoved").Should().Be(6);
        Count(result, "nonGuidSkipped").Should().Be(2, "the legacy id, once per index");
        _logger.Errors.Should().BeEmpty();
    }

    [Fact]
    public async Task ExecuteAsync_AnIndexHoldingOnlyLiveDocuments_RemovesNothingAndWritesNothing()
    {
        _dataverse.Live.Add(Doc(1));
        SeedBoth("a", Doc(1).ToString());

        var result = await RunJobAsync();

        result.Success.Should().BeTrue();
        _knowledge.DeleteBatchSizes.Should().BeEmpty();
        _discovery.DeleteBatchSizes.Should().BeEmpty();
        _knowledge.Rows.Should().ContainKey("a");
    }

    [Fact]
    public async Task ExecuteAsync_ADeletedDocumentWhoseChunksCarryAnUppercaseId_IsRemovedAndALiveOneWithAnUppercaseIdStays()
    {
        _dataverse.Live.Add(Doc(1));
        var upperLive = Doc(1).ToString().ToUpperInvariant();
        var upperDeleted = Doc(2).ToString().ToUpperInvariant();
        _knowledge.Add("live", Tenant, upperLive);
        _knowledge.Add("deleted", Tenant, upperDeleted);

        await RunJobAsync();

        _knowledge.Rows.Keys.Should().BeEquivalentTo(["live"], "the live document differs from Dataverse's id only in letter case");
    }

    [Fact]
    public async Task ExecuteAsync_MoreThanOnePageOfChunksAcrossManyDocuments_FindsDeletedDocumentsOnEveryPage()
    {
        // 1,100 documents of one chunk each: the listing takes two pages of up to 1,000 chunks. Document 5 is on the first page and
        // document 1,100 on the second.
        for (var n = 1; n <= 1100; n++)
        {
            if (n != 5 && n != 1100)
            {
                _dataverse.Live.Add(Doc(n));
            }

            SeedBoth($"c{n}", Doc(n).ToString());
        }

        var result = await RunJobAsync();

        result.Success.Should().BeTrue();
        foreach (var index in new[] { _knowledge, _discovery })
        {
            index.ListingPages.Should().Be(2, "1,100 chunks need two pages of 1,000");
            index.Rows.Should().HaveCount(1098);
            index.Rows.Should().NotContainKeys("c5", "c1100");
        }

        Count(result, "documentsRemoved").Should().Be(4);
    }

    [Fact]
    public async Task ExecuteAsync_AFullPageWhoseLastChunkHasAnApostropheInItsDocumentId_ContinuesPastIt()
    {
        // The first page is 999 live documents plus a non-GUID id containing a quote, which sorts after them and before the deleted
        // document. The next page filters "documentId gt '<that id>'", so the quote must be doubled in the filter.
        for (var n = 1; n <= 999; n++)
        {
            _dataverse.Live.Add(Doc(n));
            _knowledge.Add($"c{n}", Tenant, Doc(n).ToString());
        }

        _knowledge.Add("odd", Tenant, "000003e8'x");
        _knowledge.Add("deleted", Tenant, Doc(0x3e9).ToString());

        await RunJobAsync();

        _knowledge.Rows.Should().NotContainKey("deleted");
        _knowledge.Rows.Should().ContainKey("odd", "a non-GUID id is never removed");
        _knowledge.Rows.Should().HaveCount(1000);
        _knowledge.ListingPages.Should().Be(2);
    }

    [Fact]
    public async Task ExecuteAsync_ADocumentWithMoreThanOnePageOfChunks_IsFullyRemovedInBatchesAndTheListingStillMovesOn()
    {
        // 2,500 chunks of the deleted document sort first: page one of the listing is 1,000 chunks of that one document, so the next
        // page must start after its id (not stall on it) to find the live document behind it. Deletes show only after the run, as in
        // the real index, so every key must be collected before the first delete.
        _knowledge.DeferDeletes = true;
        var deleted = Doc(1);
        _dataverse.Live.Add(Doc(2));
        for (var i = 0; i < 2500; i++)
        {
            _knowledge.Add($"d{i:D4}", Tenant, deleted.ToString());
        }

        _knowledge.Add("live", Tenant, Doc(2).ToString());

        var result = await RunJobAsync();
        _knowledge.ApplyPendingDeletes();

        result.Success.Should().BeTrue();
        _knowledge.Rows.Keys.Should().BeEquivalentTo(["live"]);
        _knowledge.DeleteBatchSizes.Should().Equal([1000, 1000, 500], "every chunk is deleted once, in batches of up to 1,000");
        Count(result, "chunksRemoved").Should().Be(2500);
        Count(result, "documentsRemoved").Should().Be(1);
    }

    [Fact]
    public async Task ExecuteAsync_DataverseListedInSeveralPages_RemovesTheDocumentAbsentFromEveryPage()
    {
        _dataverse.PageSize = 1000;
        for (var n = 1; n <= 2500; n++)
        {
            _dataverse.Live.Add(Doc(n));
            _knowledge.Add($"c{n}", Tenant, Doc(n).ToString());
        }

        _knowledge.Add("gone", Tenant, Doc(9999).ToString());

        await RunJobAsync();

        _knowledge.Rows.Should().NotContainKey("gone");
        _knowledge.Rows.Should().HaveCount(2500, "no live document is removed");
        _dataverse.ListingCalls.Should().Equal(
            [(5000, 1, null), (5000, 2, "1000"), (5000, 3, "2000")],
            "one read per run, the page size 5,000, and each page asks with the previous page's cookie");
    }

    [Fact]
    public async Task ExecuteAsync_ReadsEveryDocumentWithoutAStateFilterAndOnlyTheId()
    {
        _dataverse.Live.Add(Doc(1));
        SeedBoth("a", Doc(1).ToString());

        await RunJobAsync();

        var query = _dataverse.Queries.Should().ContainSingle().Subject;
        query.EntityName.Should().Be("sprk_document");
        query.ColumnSet.Columns.Should().Equal("sprk_documentid");
        query.Criteria.Conditions.Should().BeEmpty("inactive documents still exist, so no statecode condition");
        query.Criteria.Filters.Should().BeEmpty();
    }

    [Fact]
    public async Task ExecuteAsync_WhenNoIndexHoldsADocumentId_DataverseIsNotRead()
    {
        _knowledge.Add("no-document", Tenant, null);

        var result = await RunJobAsync();

        result.Success.Should().BeTrue();
        _dataverse.Queries.Should().BeEmpty();
    }

    [Fact]
    public async Task ExecuteAsync_WhenTheIndexRejectsADelete_TheChunkStaysAndTheNextRunRemovesIt()
    {
        _dataverse.Live.Add(Doc(1));
        _knowledge.Add("live", Tenant, Doc(1).ToString());
        _knowledge.Add("gone-0", Tenant, Doc(2).ToString());
        _knowledge.Add("gone-1", Tenant, Doc(2).ToString());
        _knowledge.Add("gone-2", Tenant, Doc(2).ToString());
        _knowledge.RejectDeletesFor.Add("gone-1");

        var result = await RunJobAsync();

        _knowledge.Rows.Keys.Should().BeEquivalentTo(["live", "gone-1"], "the index refused one delete");
        Count(result, "documentsPartial").Should().Be(1);
        Count(result, "chunksRemoved").Should().Be(2);

        _knowledge.RejectDeletesFor.Clear();
        await RunJobAsync();
        _knowledge.Rows.Keys.Should().BeEquivalentTo(["live"]);
    }

    // ── what is never removed ───────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ExecuteAsync_WhenADocumentMissingFromTheListStillExists_RemovesNothingFromThatIndexOnly()
    {
        // U exists but the Dataverse listing leaves it out (the identity lost read access to part of the table). It is in the
        // discovery index only, so that pass is refused, and the knowledge pass is unaffected.
        var unlisted = Doc(7);
        _dataverse.Live.Add(Doc(1));
        _dataverse.Unlisted.Add(unlisted);
        _discovery.Add("unlisted", Tenant, unlisted.ToString());
        SeedBoth("gone", Doc(2).ToString());

        var result = await RunJobAsync();

        result.Success.Should().BeTrue();
        result.ErrorMessage.Should().Contain("1 of 2", "an incomplete list is reported, not only logged");
        _discovery.Rows.Keys.Should().BeEquivalentTo(["unlisted", "gone"], "an incomplete list is no proof of deletion, so not even the deleted document goes");
        _knowledge.Rows.Should().BeEmpty("the knowledge index lists only the deleted document");
        _logger.Errors.Should().ContainSingle().Which.Should().Contain(DiscoveryName);
    }

    [Fact]
    public async Task ExecuteAsync_WhenOnlyTheKnowledgePassIsRefused_TheRunFailsAfterTheDiscoveryIndexIsSwept()
    {
        var unlisted = Doc(7);
        _dataverse.Live.Add(Doc(1));
        _dataverse.Unlisted.Add(unlisted);
        _knowledge.Add("unlisted", Tenant, unlisted.ToString());
        SeedBoth("gone", Doc(2).ToString());

        var act = () => CreateJob().ExecuteAsync(Run(), CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>("the knowledge index is the one search reads, so the host retries the run");
        _knowledge.Rows.Keys.Should().BeEquivalentTo(["unlisted", "gone"], "an incomplete list is no proof of deletion");
        _discovery.Rows.Should().BeEmpty("the discovery pass still ran before the run failed");
    }

    [Fact]
    public async Task ExecuteAsync_WhenEveryIndexListsADocumentThatStillExists_TheRunFailsAndNothingIsRemoved()
    {
        var unlisted = Doc(7);
        _dataverse.Live.Add(Doc(1));
        _dataverse.Unlisted.Add(unlisted);
        SeedBoth("unlisted", unlisted.ToString());
        SeedBoth("gone", Doc(2).ToString());

        var act = () => CreateJob().ExecuteAsync(Run(), CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>("every index pass faulted, so the host retries the run");
        _knowledge.Rows.Keys.Should().BeEquivalentTo(["unlisted", "gone"]);
        _discovery.Rows.Keys.Should().BeEquivalentTo(["unlisted", "gone"]);
        _logger.Errors.Should().HaveCount(2).And.Contain(e => e.Contains(KnowledgeName)).And.Contain(e => e.Contains(DiscoveryName));
    }

    [Fact]
    public async Task ExecuteAsync_WhenAReadBackFailsWithAnotherError_RemovesNothing()
    {
        _dataverse.Live.Add(Doc(1));
        _dataverse.ReadBackFailure = new TimeoutException("Dataverse did not answer");
        SeedBoth("live", Doc(1).ToString());
        SeedBoth("gone", Doc(2).ToString());

        var act = () => CreateJob().ExecuteAsync(Run(), CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>("a refused read is not \"not found\", and both passes faulted");
        _knowledge.Rows.Keys.Should().BeEquivalentTo(["live", "gone"]);
        _discovery.Rows.Keys.Should().BeEquivalentTo(["live", "gone"]);
    }

    [Fact]
    public async Task ExecuteAsync_WhenAReadBackFailsWithOnlyTheWordsDoesNotExist_RemovesNothing()
    {
        // The text alone is not the typed not-found answer: a read that removes chunks trusts only the fault code.
        _dataverse.Live.Add(Doc(1));
        _dataverse.ReadBackFailure = new InvalidOperationException($"Entity 'sprk_document' With Id = {Doc(2)} Does Not Exist");
        SeedBoth("live", Doc(1).ToString());
        SeedBoth("gone", Doc(2).ToString());

        var act = () => CreateJob().ExecuteAsync(Run(), CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>("an untyped failure is not \"not found\", and both passes faulted");
        _knowledge.Rows.Keys.Should().BeEquivalentTo(["live", "gone"]);
        _discovery.Rows.Keys.Should().BeEquivalentTo(["live", "gone"]);
    }

    [Fact]
    public async Task ExecuteAsync_WhenAReadBackReportsNotFoundInsideAWrapper_StillCountsAsDeleted()
    {
        _dataverse.Live.Add(Doc(1));
        _dataverse.WrapNotFound = true;
        _knowledge.Add("gone", Tenant, Doc(2).ToString());

        await RunJobAsync();

        _knowledge.Rows.Should().BeEmpty();
    }

    [Fact]
    public async Task ExecuteAsync_WhenDataverseCannotBeRead_TheRunFailsAndNothingIsRemoved()
    {
        _dataverse.ListingFailure = new TimeoutException("Dataverse did not answer");
        SeedBoth("gone", Doc(2).ToString());

        var act = () => CreateJob().ExecuteAsync(Run(), CancellationToken.None);

        await act.Should().ThrowAsync<TimeoutException>("a failed read is never taken for an empty table; the host retries");
        _knowledge.Rows.Should().ContainKey("gone");
        _discovery.Rows.Should().ContainKey("gone");
        _dataverse.ReadBacks.Should().BeEmpty();
    }

    [Fact]
    public async Task ExecuteAsync_WhenDataverseReturnsNoDocumentsWhileTheIndexesHoldSome_RemovesNothing()
    {
        SeedBoth("a", Doc(1).ToString());
        SeedBoth("b", Doc(2).ToString());

        var result = await RunJobAsync();

        result.Success.Should().BeTrue();
        Count(result, "emptyDataverseGuards").Should().Be(2);
        _knowledge.Rows.Should().HaveCount(2, "no documents at all looks like a lost read permission, not two deletions");
        _discovery.Rows.Should().HaveCount(2);
        _dataverse.ReadBacks.Should().BeEmpty();
        _logger.Warnings.Should().HaveCount(2);
    }

    // ── skips and registration ──────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ExecuteAsync_WithoutTheDiscoveryClient_SweepsTheKnowledgeIndexOnly()
    {
        _dataverse.Live.Add(Doc(1));
        SeedBoth("gone", Doc(2).ToString());

        var result = await RunJobAsync(CreateJob(discoveryRegistered: false));

        result.Success.Should().BeTrue();
        _knowledge.Rows.Should().BeEmpty();
        _discovery.Rows.Should().ContainKey("gone");
        Count(result, "indexesAttempted").Should().Be(1);
    }

    [Theory]
    [InlineData("no-tenant")]
    [InlineData("no-ai")]
    [InlineData("disabled")]
    public async Task ExecuteAsync_WhenItCannotRun_SkipsAndTouchesNothing(string reason)
    {
        SeedBoth("gone", Doc(2).ToString());
        var job = reason switch
        {
            "no-tenant" => CreateJob(tenant: null),
            "no-ai" => CreateJob(aiRegistered: false),
            _ => CreateJob(enabled: false),
        };

        var result = await RunJobAsync(job);

        result.Skipped.Should().BeTrue();
        result.Success.Should().BeTrue();
        _knowledge.Rows.Should().ContainKey("gone");
        _dataverse.Queries.Should().BeEmpty();
    }

    [Fact]
    public async Task ExecuteAsync_WhenCancelled_ThrowsInsteadOfCountingAFault()
    {
        _dataverse.Live.Add(Doc(1));
        SeedBoth("a", Doc(1).ToString());
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        var act = () => CreateJob().ExecuteAsync(Run(), cancelled.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("true", true)]
    [InlineData("false", false)]
    public void TheJobIsRegisteredWithItsScheduleAndTheEnabledSwitch(string? enabled, bool expectedEnabled)
    {
        var settings = new Dictionary<string, string?>();
        if (enabled is not null)
        {
            settings["DeletedDocumentIndexSweep:Enabled"] = enabled;
        }

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDistributedMemoryCache();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddAnalysisServicesModule(configuration);

        using var provider = services.BuildServiceProvider();
        var registration = provider.GetServices<ScheduledJobRegistration>().Single(r => r.Job.JobId == "deleted-document-index-sweep");

        registration.Enabled.Should().Be(expectedEnabled);
        registration.CronSchedule.Should().Be("40 */6 * * *");
        registration.ToDefinition().Enabled.Should().Be(expectedEnabled);
    }

    // ── IsRecordNotFound ────────────────────────────────────────────────────────────────────────────────────────────

    private static FaultException<OrganizationServiceFault> Fault(int code, string reason) =>
        new(new OrganizationServiceFault { ErrorCode = code }, new FaultReason(reason));

    [Fact]
    public void IsRecordNotFound_TheTypedFaultForAMissingRow_IsNotFound()
    {
        // The reason text is deliberately unrelated: the typed code alone decides.
        DataverseServiceClientImpl.IsRecordNotFound(Fault(unchecked((int)0x80040217), "x")).Should().BeTrue();
    }

    [Fact]
    public void IsRecordNotFound_TheTypedFaultNestedInAWrapper_IsNotFound()
    {
        var wrapped = new InvalidOperationException("retrieve failed", new AggregateException(Fault(unchecked((int)0x80040217), "x")));

        DataverseServiceClientImpl.IsRecordNotFound(wrapped).Should().BeTrue();
    }

    [Theory]
    [InlineData("Entity 'sprk_document' With Id = 5f3c1c52-8a0e-4b1b-9c1e-6f1d2a3b4c5d Does Not Exist")]
    [InlineData("entity 'sprk_document' with id = 5f3c1c52-8a0e-4b1b-9c1e-6f1d2a3b4c5d does not exist")]
    [InlineData("The request failed with 0X80040217")]
    public void IsRecordNotFound_TheRealMessageInAPlainException_IsNotFoundWhateverItsLetterCase(string message)
    {
        DataverseServiceClientImpl.IsRecordNotFound(new Exception(message)).Should().BeTrue();
    }

    [Fact]
    public void IsRecordNotFound_AnAttributeThatDoesNotExist_IsNotARowNotFound()
    {
        DataverseServiceClientImpl.IsRecordNotFound(new Exception("'sprk_document' entity doesn't contain attribute with Name = 'sprk_x'. The attribute does not exist"))
            .Should().BeFalse();
    }

    [Theory]
    [InlineData(unchecked((int)0x80060891), "boom")]
    [InlineData(unchecked((int)0x80060892), "boom")]
    [InlineData(unchecked((int)0x80060891), "A record with the specified key values does not exist in sprk_document entity")]
    public void IsRecordNotFound_AFaultWithAnotherCode_IsNotAMissingRow(int code, string reason)
    {
        DataverseServiceClientImpl.IsRecordNotFound(Fault(code, reason)).Should().BeFalse(
            "a typed fault says what it is; only 0x80040217 is a missing row");
    }

    [Fact]
    public void IsRecordNotFound_AWrapperWhoseTextRepeatsAnotherFaultsMessage_IsNotAMissingRow()
    {
        // The shape this class's own upsert wrappers take: the text says "does not exist", the inner typed fault says "no key match".
        var inner = Fault(unchecked((int)0x80060891), "A record with the specified key values does not exist in sprk_document entity");
        var wrapper = new InvalidOperationException(
            "Failed to upsert sprk_document: A record with the specified key values does not exist in sprk_document entity", inner);

        DataverseServiceClientImpl.IsRecordNotFound(wrapper).Should().BeFalse("the inner fault's code decides, not the wrapper's text");
    }

    [Fact]
    public void IsRecordNotFound_OtherExceptionsAndNull_AreNotNotFound()
    {
        DataverseServiceClientImpl.IsRecordNotFound(new TimeoutException("Dataverse did not answer")).Should().BeFalse();
        DataverseServiceClientImpl.IsRecordNotFound(null).Should().BeFalse();
    }

    // ── the in-memory Dataverse ─────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The two Dataverse calls the job makes: a paged listing of <c>sprk_document</c> ids (a paging cookie carries the offset) and a
    /// by-id read that throws the typed "does not exist" fault for a missing row, as the live service does.
    /// </summary>
    private sealed class FakeDataverse
    {
        public FakeDataverse()
        {
            var mock = new Mock<IGenericEntityService>();
            mock.Setup(s => s.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((QueryExpression query, CancellationToken _) => List(query));
            mock.Setup(s => s.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string table, Guid id, string[] _, CancellationToken _) => Read(table, id));
            Service = mock.Object;
        }

        public IGenericEntityService Service { get; }

        /// <summary>The documents the listing returns.</summary>
        public List<Guid> Live { get; } = [];

        /// <summary>Documents a direct read finds although the listing leaves them out.</summary>
        public HashSet<Guid> Unlisted { get; } = [];

        public int PageSize { get; set; } = 5000;

        public Exception? ListingFailure { get; set; }

        public Exception? ReadBackFailure { get; set; }

        public bool WrapNotFound { get; set; }

        public List<QueryExpression> Queries { get; } = [];

        public List<(int Count, int PageNumber, string? Cookie)> ListingCalls { get; } = [];

        public List<Guid> ReadBacks { get; } = [];

        private EntityCollection List(QueryExpression query)
        {
            if (ListingFailure is not null)
            {
                throw ListingFailure;
            }

            if (!Queries.Contains(query))
            {
                Queries.Add(query);
            }

            ListingCalls.Add((query.PageInfo.Count, query.PageInfo.PageNumber, query.PageInfo.PagingCookie));
            var offset = query.PageInfo.PagingCookie is { } cookie ? int.Parse(cookie) : 0;
            var take = Math.Min(query.PageInfo.Count, PageSize);
            var page = new EntityCollection(Live.Skip(offset).Take(take).Select(id => new Entity("sprk_document", id)).ToList())
            {
                MoreRecords = offset + take < Live.Count,
                PagingCookie = (offset + take).ToString(),
            };
            return page;
        }

        private Entity Read(string table, Guid id)
        {
            table.Should().Be("sprk_document");
            ReadBacks.Add(id);
            if (ReadBackFailure is not null)
            {
                throw ReadBackFailure;
            }

            if (Live.Contains(id) || Unlisted.Contains(id))
            {
                return new Entity(table, id);
            }

            var fault = Fault(unchecked((int)0x80040217), $"Entity '{table}' With Id = {id} Does Not Exist");
            throw WrapNotFound ? new InvalidOperationException("Retrieve failed", fault) : fault;
        }
    }

    // ── a captured log ──────────────────────────────────────────────────────────────────────────────────────────────

    private sealed class ListLogger : ILogger<DeletedDocumentIndexSweepJob>
    {
        private readonly List<(LogLevel Level, string Message)> _entries = [];

        public List<string> Errors => _entries.Where(e => e.Level == LogLevel.Error).Select(e => e.Message).ToList();

        public List<string> Warnings => _entries.Where(e => e.Level == LogLevel.Warning).Select(e => e.Message).ToList();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => NullScope.Instance;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            _entries.Add((logLevel, formatter(state, exception)));

        private sealed class NullScope : IDisposable
        {
            public static readonly NullScope Instance = new();

            public void Dispose()
            {
            }
        }
    }

    // ── an index, in memory ─────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// One search index's wire, in memory. It answers the job's two queries — the tenant's document-id listing (ordered by document id,
    /// optionally after a given id) and one document's chunks — from what it holds, and applies delete batches. A query of any other
    /// shape is recorded in <see cref="UnmatchedQueries"/> and answered with nothing.
    /// </summary>
    private sealed partial class InMemoryIndex : HttpMessageHandler
    {
        public Dictionary<string, JsonObject> Rows { get; } = new(StringComparer.Ordinal);

        public List<int> DeleteBatchSizes { get; } = [];

        public HashSet<string> RejectDeletesFor { get; } = new(StringComparer.Ordinal);

        public List<string> UnmatchedQueries { get; } = [];

        public int ListingPages { get; private set; }

        public bool DeferDeletes { get; set; }

        public List<string> PendingDeletes { get; } = [];

        public void ApplyPendingDeletes()
        {
            foreach (var id in PendingDeletes)
            {
                Rows.Remove(id);
            }

            PendingDeletes.Clear();
        }

        public SearchClient Client(string indexName) => new(
            new Uri("https://test-search.search.windows.net"),
            indexName,
            new AzureKeyCredential(Guid.NewGuid().ToString("N")),
            new SearchClientOptions { Transport = new HttpClientTransport(new HttpClient(this, disposeHandler: false)), Retry = { MaxRetries = 0 } });

        public void Add(string id, string tenantId, string? documentId) => Rows[id] = new JsonObject
        {
            ["id"] = id,
            ["tenantId"] = tenantId,
            ["documentId"] = documentId,
        };

        private static string Unescape(string literal) => literal.Replace("''", "'", StringComparison.Ordinal);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? "{}" : await request.Content.ReadAsStringAsync(cancellationToken);
            var root = JsonNode.Parse(body)!.AsObject();

            if (request.RequestUri!.AbsolutePath.Contains("search.post.search", StringComparison.Ordinal))
            {
                return Search(root);
            }

            var keys = new JsonArray();
            var deletes = 0;
            foreach (var action in root["value"]!.AsArray())
            {
                var document = action!.AsObject();
                var id = document["id"]!.GetValue<string>();
                if (document["@search.action"]?.GetValue<string>() != "delete")
                {
                    UnmatchedQueries.Add($"index action {document["@search.action"]}");
                    continue;
                }

                deletes++;
                if (RejectDeletesFor.Contains(id))
                {
                    keys.Add(new JsonObject { ["key"] = id, ["status"] = false, ["statusCode"] = 503, ["errorMessage"] = "busy" });
                    continue;
                }

                // Deleting a chunk that is already gone succeeds, as in the real index. With DeferDeletes the chunk stays visible to
                // searches until ApplyPendingDeletes, as the real index shows a delete only after a delay.
                if (DeferDeletes)
                {
                    PendingDeletes.Add(id);
                }
                else
                {
                    Rows.Remove(id);
                }

                keys.Add(new JsonObject { ["key"] = id, ["status"] = true, ["statusCode"] = 200 });
            }

            DeleteBatchSizes.Add(deletes);
            return Json(new JsonObject { ["value"] = keys });
        }

        private HttpResponseMessage Search(JsonObject root)
        {
            var filterText = root["filter"]?.GetValue<string>() ?? string.Empty;
            var orderBy = root["orderby"]?.GetValue<string>();
            var select = root["select"]?.GetValue<string>();
            var top = root["top"]?.GetValue<int>() ?? 50;

            var skip = root["skip"]?.GetValue<int>() ?? 0;
            if (top == 1000)
            {
                var listing = Listing().Match(filterText);
                if (listing.Success && root["skip"] is null && orderBy == "documentId asc" && select == "documentId")
                {
                    ListingPages++;
                    var tenant = Unescape(listing.Groups[1].Value);
                    var after = listing.Groups[2].Success ? Unescape(listing.Groups[2].Value) : null;
                    var hits = Rows.Values
                        .Where(row => row["tenantId"]!.GetValue<string>() == tenant && row["documentId"] is not null)
                        .Where(row => after is null || string.CompareOrdinal(row["documentId"]!.GetValue<string>(), after) > 0)
                        .OrderBy(row => row["documentId"]!.GetValue<string>(), StringComparer.Ordinal)
                        .ThenBy(row => row["id"]!.GetValue<string>(), StringComparer.Ordinal)
                        .Take(top)
                        .Select(row => (JsonNode?)new JsonObject
                        {
                            ["@search.score"] = 1.0,
                            ["documentId"] = row["documentId"]!.GetValue<string>(),
                        })
                        .ToArray();
                    return Json(new JsonObject { ["value"] = new JsonArray(hits) });
                }

                var perDocument = PerDocument().Match(filterText);
                if (perDocument.Success && orderBy is null && select == "id")
                {
                    var tenant = Unescape(perDocument.Groups[1].Value);
                    var documentId = Unescape(perDocument.Groups[2].Value);
                    var hits = Rows.Values
                        .Where(row => row["tenantId"]!.GetValue<string>() == tenant && row["documentId"]?.GetValue<string>() == documentId)
                        .OrderBy(row => row["id"]!.GetValue<string>(), StringComparer.Ordinal)
                        .Skip(skip)
                        .Take(top)
                        .Select(row => (JsonNode?)new JsonObject { ["@search.score"] = 1.0, ["id"] = row["id"]!.GetValue<string>() })
                        .ToArray();
                    return Json(new JsonObject { ["value"] = new JsonArray(hits) });
                }
            }

            UnmatchedQueries.Add($"filter={filterText}; orderby={orderBy}; select={select}; top={top}; skip={root["skip"]}");
            return Json(new JsonObject { ["value"] = new JsonArray() });
        }

        private static HttpResponseMessage Json(JsonObject body) =>
            new(HttpStatusCode.OK) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };

        [GeneratedRegex(@"^tenantId eq '((?:[^']|'')*)' and documentId ne null(?: and documentId gt '((?:[^']|'')*)')?$")]
        private static partial Regex Listing();

        [GeneratedRegex(@"^tenantId eq '((?:[^']|'')*)' and documentId eq '((?:[^']|'')*)'$")]
        private static partial Regex PerDocument();
    }
}
