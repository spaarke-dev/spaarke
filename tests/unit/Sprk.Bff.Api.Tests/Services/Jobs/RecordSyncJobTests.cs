using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Azure;
using Azure.Core.Pipeline;
using Azure.Identity;
using Azure.Search.Documents;
using Azure.Search.Documents.Models;
using FluentAssertions;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Sprk.Bff.Api.Services.Jobs;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Jobs;

/// <summary>
/// Unit tests for RecordSyncJob — AIPU2-041.
///
/// Tests cover:
///   (a) Watermark is read on start and updated on success.
///   (b) Watermark is NOT updated on failure — next run re-syncs failed records.
///   (c) Documents are batched in groups of 50.
///   (d) 429 response triggers retry with backoff.
///   (e) Cancellation token is honoured — job stops cleanly mid-batch.
///   (f) Disabled kill-switch prevents any work.
///   (g) Missing configuration short-circuits cleanly.
///   (h) MapToSearchDocument produces correct field values.
/// </summary>
[Trait("status", "repaired")]
public class RecordSyncJobTests
{
    // ─────────────────────────────────────────────────────────────────────────
    // Helpers
    // ─────────────────────────────────────────────────────────────────────────

    private static RecordSyncOptions DefaultOptions() => new()
    {
        Enabled = true,
        IntervalMinutes = 30,
        AiSearchEndpoint = "https://test.search.windows.net",
        AiSearchApiKey = "test-key",
        DataverseEnvironmentUrl = "https://spaarkedev1.crm.dynamics.com",
    };

    private static (RecordSyncJob job, Mock<IDistributedCache> cache, Mock<IHttpClientFactory> factory)
        CreateJob(RecordSyncOptions? options = null)
    {
        var cacheMock = new Mock<IDistributedCache>();
        var factoryMock = new Mock<IHttpClientFactory>();
        var loggerMock = new Mock<ILogger<RecordSyncJob>>();
        var opts = Options.Create(options ?? DefaultOptions());

        var configuration = new ConfigurationBuilder().Build();
        var job = new RecordSyncJob(
            cacheMock.Object,
            factoryMock.Object,
            configuration,
            opts,
            new DefaultAzureCredential(),
            TimeProvider.System,
            loggerMock.Object,
            TestMigrationGuard.Native());

        return (job, cacheMock, factoryMock);
    }

    // ─────────────────────────────────────────────────────────────────────────
    // (f) Disabled — since #3321 the job is an ADR-036 scheduled job: RecordSync:Enabled is the registration's enabled flag, so
    // a disabled job is never dispatched by the host. The old StartAsync test of the timer loop went with the loop.
    // ─────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(15, "*/15 * * * *")]
    [InlineData(30, "*/30 * * * *")]
    [InlineData(60, "0 * * * *")]
    [InlineData(7, "*/30 * * * *")]
    [InlineData(0, "*/30 * * * *")]
    public void CronFor_IntervalMinutes_RunsAtThatIntervalOrEvery30Minutes(int intervalMinutes, string expected)
    {
        RecordSyncJob.CronFor(intervalMinutes).Should().Be(expected);
    }

    // ─────────────────────────────────────────────────────────────────────────
    // (g) Missing endpoint — no crash, no work
    // ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ExecuteAsync_WhenAiSearchEndpointMissing_SkipsTheRunAndReadsNothing()
    {
        // Arrange
        var opts = DefaultOptions();
        opts.AiSearchEndpoint = string.Empty;
        var (job, cache, factory) = CreateJob(opts);

        // Act — should not throw
        var result = await job.ExecuteAsync(
            new Spaarke.Scheduling.JobRunContext(Guid.NewGuid(), "corr", Spaarke.Scheduling.JobRunTrigger.Scheduled, new Dictionary<string, object>()),
            CancellationToken.None);

        // Assert
        result.Success.Should().BeTrue();
        result.Skipped.Should().BeTrue();
        cache.Verify(
            c => c.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
        factory.Verify(f => f.CreateClient(It.IsAny<string>()), Times.Never);
    }

    // ─────────────────────────────────────────────────────────────────────────
    // (a) Watermark is read at the start of each entity sync
    // ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ReadWatermarkAsync_WhenCacheEmpty_ReturnsDataverseSafeMinWatermark()
    {
        // Arrange
        var (job, cache, _) = CreateJob();

        cache.Setup(c => c.GetAsync("recordsync:watermark:sprk_matter", It.IsAny<CancellationToken>()))
             .ReturnsAsync((byte[]?)null);

        // Act
        var watermark = await job.ReadWatermarkAsync("sprk_matter", CancellationToken.None);

        // Assert
        // Production returns 1900-01-01 (DataverseSafeMinWatermark), not DateTime.MinValue,
        // because Dataverse's CrmDateTime rejects year 0001 with error 0x80040239.
        // See RecordSyncJob.DataverseSafeMinWatermark for full rationale.
        var expected = new DateTimeOffset(1900, 1, 1, 0, 0, 0, TimeSpan.Zero);
        watermark.Should().Be(expected,
            "a missing watermark should default to the Dataverse-safe minimum (1900-01-01) so a full initial sync is triggered without violating CrmDateTime bounds");
    }

    [Fact]
    public async Task ReadWatermarkAsync_WhenCacheHasValue_ReturnsParsedDateTimeOffset()
    {
        // Arrange
        var (job, cache, _) = CreateJob();
        var stored = new DateTimeOffset(2026, 5, 10, 12, 0, 0, TimeSpan.Zero);
        var bytes = Encoding.UTF8.GetBytes(stored.ToString("O"));

        cache.Setup(c => c.GetAsync("recordsync:watermark:sprk_matter", It.IsAny<CancellationToken>()))
             .ReturnsAsync(bytes);

        // Act
        var watermark = await job.ReadWatermarkAsync("sprk_matter", CancellationToken.None);

        // Assert
        watermark.Should().BeCloseTo(stored, TimeSpan.FromSeconds(1));
    }

    // ─────────────────────────────────────────────────────────────────────────
    // (a) Watermark is written after a successful sync
    // ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task WriteWatermarkAsync_PersistsValueToCache()
    {
        // Arrange
        var (job, cache, _) = CreateJob();
        var watermark = new DateTimeOffset(2026, 5, 17, 9, 0, 0, TimeSpan.Zero);
        byte[]? captured = null;

        cache.Setup(c => c.SetAsync(
                "recordsync:watermark:sprk_matter",
                It.IsAny<byte[]>(),
                It.IsAny<DistributedCacheEntryOptions>(),
                It.IsAny<CancellationToken>()))
             .Callback<string, byte[], DistributedCacheEntryOptions, CancellationToken>(
                 (_, data, _, _) => captured = data)
             .Returns(Task.CompletedTask);

        // Act
        await job.WriteWatermarkAsync("sprk_matter", watermark, CancellationToken.None);

        // Assert
        captured.Should().NotBeNull("watermark bytes must be written to the cache");
        var written = DateTimeOffset.Parse(Encoding.UTF8.GetString(captured!));
        written.Should().BeCloseTo(watermark, TimeSpan.FromSeconds(1));
    }

    // ─────────────────────────────────────────────────────────────────────────
    // (b) Watermark NOT advanced when AI Search upload fails
    // ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task SyncEntityAsync_WhenUploadThrows_WatermarkIsNotAdvanced()
    {
        // Arrange
        var (job, cache, _) = CreateJob();

        // Watermark returns epoch
        cache.Setup(c => c.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
             .ReturnsAsync((byte[]?)null);

        // Create a testable subclass that stubs out the I/O methods.
        var testJob = new TestableRecordSyncJob(
            cache.Object,
            Mock.Of<IHttpClientFactory>(),
            Options.Create(DefaultOptions()),
            Mock.Of<ILogger<RecordSyncJob>>());

        testJob.DataverseRecordsToReturn = BuildFakeDataverseRecords(1);
        testJob.UploadShouldThrow = true; // upload always fails

        // Act
        Func<Task> act = async () =>
            await testJob.SyncEntityAsync(EntityConfigs[0], CancellationToken.None);

        // Assert
        await act.Should().ThrowAsync<Exception>("upload failure should propagate");

        cache.Verify(
            c => c.SetAsync(
                It.IsAny<string>(),
                It.IsAny<byte[]>(),
                It.IsAny<DistributedCacheEntryOptions>(),
                It.IsAny<CancellationToken>()),
            Times.Never,
            "watermark MUST NOT be advanced when the upload fails");
    }

    // ─────────────────────────────────────────────────────────────────────────
    // (c) Documents are batched in groups of 50
    // ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task SyncEntityAsync_With110Records_UploadsThreeBatches()
    {
        // Arrange
        var (_, cache, _) = CreateJob();

        cache.Setup(c => c.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
             .ReturnsAsync((byte[]?)null);

        cache.Setup(c => c.SetAsync(
                It.IsAny<string>(),
                It.IsAny<byte[]>(),
                It.IsAny<DistributedCacheEntryOptions>(),
                It.IsAny<CancellationToken>()))
             .Returns(Task.CompletedTask);

        var testJob = new TestableRecordSyncJob(
            cache.Object,
            Mock.Of<IHttpClientFactory>(),
            Options.Create(DefaultOptions()),
            Mock.Of<ILogger<RecordSyncJob>>());

        testJob.DataverseRecordsToReturn = BuildFakeDataverseRecords(110);

        // Act
        var count = await testJob.SyncEntityAsync(EntityConfigs[0], CancellationToken.None);

        // Assert
        count.Should().Be(110);
        testJob.UploadCallBatchSizes.Should().HaveCount(3,
            "110 records / 50 per batch = 3 upload calls");
        testJob.UploadCallBatchSizes[0].Should().Be(50);
        testJob.UploadCallBatchSizes[1].Should().Be(50);
        testJob.UploadCallBatchSizes[2].Should().Be(10);
    }

    // ─────────────────────────────────────────────────────────────────────────
    // (d) 429 triggers retry with backoff
    // ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task UploadBatchWithRetryAsync_On429_RetriesUpToMaxRetries()
    {
        // Arrange — use a testable job that counts retry attempts
        var testJob = new TestableRecordSyncJob(
            Mock.Of<IDistributedCache>(),
            Mock.Of<IHttpClientFactory>(),
            Options.Create(DefaultOptions()),
            Mock.Of<ILogger<RecordSyncJob>>());

        // Fail with 429 on attempts 1 and 2, succeed on attempt 3.
        testJob.UploadFailuresBeforeSuccess = 2;

        var batch = BuildFakeSearchDocuments(5);

        // Act — should not throw (succeeds on third attempt)
        await testJob.UploadBatchWithRetryAsync(batch, "sprk_matter", CancellationToken.None);

        // Assert
        testJob.UploadAttempts.Should().Be(3,
            "should retry twice before succeeding on the third attempt");
    }

    [Fact]
    public async Task UploadBatchWithRetryAsync_On429AllRetries_ThrowsAfterMaxRetries()
    {
        // Arrange
        var testJob = new TestableRecordSyncJob(
            Mock.Of<IDistributedCache>(),
            Mock.Of<IHttpClientFactory>(),
            Options.Create(DefaultOptions()),
            Mock.Of<ILogger<RecordSyncJob>>());

        testJob.UploadFailuresBeforeSuccess = int.MaxValue; // never succeeds

        var batch = BuildFakeSearchDocuments(5);

        // Act
        Func<Task> act = async () =>
            await testJob.UploadBatchWithRetryAsync(batch, "sprk_matter", CancellationToken.None);

        // Assert
        await act.Should().ThrowAsync<RequestFailedException>(
            "after 3 retries all resulting in 429, the exception should be rethrown");

        testJob.UploadAttempts.Should().Be(3, "exactly 3 attempts before giving up");
    }

    // ─────────────────────────────────────────────────────────────────────────
    // (e) Cancellation token is honoured
    // ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task SyncEntityAsync_WhenCancelledMidBatch_StopsCleanly()
    {
        // Arrange
        using var cts = new CancellationTokenSource();

        var cacheMock = new Mock<IDistributedCache>();
        cacheMock.Setup(c => c.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                 .ReturnsAsync((byte[]?)null);

        var testJob = new TestableRecordSyncJob(
            cacheMock.Object,
            Mock.Of<IHttpClientFactory>(),
            Options.Create(DefaultOptions()),
            Mock.Of<ILogger<RecordSyncJob>>());

        // 100 records => 2 batches of 50.  Cancel after first batch upload.
        testJob.DataverseRecordsToReturn = BuildFakeDataverseRecords(100);
        testJob.OnUploadCallback = () => cts.Cancel();

        // Act
        Func<Task> act = async () =>
            await testJob.SyncEntityAsync(EntityConfigs[0], cts.Token);

        // Assert — OperationCanceledException is expected (clean shutdown)
        await act.Should().ThrowAsync<OperationCanceledException>(
            "cancellation between batches should surface as OperationCanceledException");

        testJob.UploadAttempts.Should().Be(1,
            "should only complete the first batch before cancellation stops the loop");
    }

    // ─────────────────────────────────────────────────────────────────────────
    // (h) MapToSearchDocument — field mapping correctness
    // ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public void MapToSearchDocument_Matter_MapsAllFieldsCorrectly()
    {
        // Arrange
        var config = EntityConfigs[0]; // sprk_matter

        var json = JsonDocument.Parse("""
            {
                "sprk_matterid": "abc-123",
                "sprk_mattername": "Acme Corp Matter",
                "sprk_matterdescription": "Employment dispute",
                "sprk_matternumber": "MAT-2026-001",
                "modifiedon": "2026-05-17T09:00:00Z"
            }
            """);
        var record = json.RootElement;

        // Act
        var doc = RecordSyncJob.MapToSearchDocument(record, config);

        // Assert
        doc.Id.Should().Be("sprk_matter_abc-123");
        doc.RecordType.Should().Be("sprk_matter");
        doc.RecordName.Should().Be("Acme Corp Matter");
        doc.RecordDescription.Should().Be("Employment dispute");
        doc.ReferenceNumbers.Should().ContainSingle().Which.Should().Be("MAT-2026-001");
        doc.Keywords.Should().Contain("Acme Corp Matter");
        doc.Keywords.Should().Contain("MAT-2026-001");
        doc.DataverseRecordId.Should().Be("abc-123");
        doc.DataverseEntityName.Should().Be("sprk_matter");
        doc.LastModified.Year.Should().Be(2026);
        doc.Organizations.Should().BeEmpty();
        doc.People.Should().BeEmpty();
    }

    [Fact]
    public void MapToSearchDocument_Contact_MapsNoReferenceNumber()
    {
        // Arrange — contact has no ReferenceField
        var config = EntityConfigs.First(e => e.EntityLogicalName == "contact");

        var json = JsonDocument.Parse("""
            {
                "contactid": "cid-456",
                "fullname": "Jane Doe",
                "description": "Senior counsel",
                "jobtitle": "Partner",
                "modifiedon": "2026-05-17T10:00:00Z"
            }
            """);
        var record = json.RootElement;

        // Act
        var doc = RecordSyncJob.MapToSearchDocument(record, config);

        // Assert
        doc.Id.Should().Be("contact_cid-456");
        doc.RecordName.Should().Be("Jane Doe");
        doc.ReferenceNumbers.Should().BeEmpty("contacts have no reference field");
        doc.Keywords.Should().Be("Jane Doe");
    }

    // ─────────────────────────────────────────────────────────────────────────
    // (i) Task 042 — organizations and people from the record's party lookups (owner decisions 2026-12-09). People are contact rows,
    //     organizations are sprk_organization rows; the name is the lookup's formatted-value annotation, read from the page's own
    //     response. The tests map through the job's real catalogue (RecordSyncJob.Entities), not the local copy below.
    // ─────────────────────────────────────────────────────────────────────────

    private const string Fv = "@OData.Community.Display.V1.FormattedValue";

    private static EntityConfig Catalogue(string recordType) => RecordSyncJob.Entities.Single(e => e.EntityLogicalName == recordType);

    private static RecordSearchDocument Map(string recordType, string json) =>
        RecordSyncJob.MapToSearchDocument(JsonDocument.Parse(json).RootElement, Catalogue(recordType), "tenant-1");

    [Fact]
    public void MapToSearchDocument_MatterWithLawFirmAndAttorney_FillsBothLists()
    {
        var doc = Map("sprk_matter", $$"""
            {
                "sprk_matterid": "m-1", "sprk_mattername": "Acme v. Beta", "modifiedon": "2026-05-17T09:00:00Z",
                "_sprk_assignedlawfirm1_value": "11111111-0000-4000-8000-000000000001",
                "_sprk_assignedlawfirm1_value{{Fv}}": "Smith & Jones LLP",
                "_sprk_assignedattorney1_value": "22222222-0000-4000-8000-000000000001",
                "_sprk_assignedattorney1_value{{Fv}}": "Jane Doe"
            }
            """);

        doc.Organizations.Should().Equal("Smith & Jones LLP");
        doc.People.Should().Equal("Jane Doe");
        doc.Id.Should().Be("sprk_matter_m-1");
    }

    [Fact]
    public void MapToSearchDocument_MatterWithBillingFirmAndBillingResponsible_BothAreOrganizations_AndNoBillingContactIsRead()
    {
        // sprk_billingresponsible targets sprk_organization (SpaarkeMaster relationship XML), so it is an organization; matter and
        // project have no billing-contact column and sprk_assignedoutsidecounsel is not in the solution files.
        var doc = Map("sprk_matter", $$"""
            {
                "sprk_matterid": "m-2", "modifiedon": "2026-05-17T09:00:00Z",
                "_sprk_billingfirm_value": "11111111-0000-4000-8000-000000000002",
                "_sprk_billingfirm_value{{Fv}}": "Billing Firm LLP",
                "_sprk_billingresponsible_value": "11111111-0000-4000-8000-000000000003",
                "_sprk_billingresponsible_value{{Fv}}": "Client Billing Entity",
                "_sprk_assignedoutsidecounsel_value": "11111111-0000-4000-8000-000000000004",
                "_sprk_assignedoutsidecounsel_value{{Fv}}": "Outside Counsel PC"
            }
            """);

        doc.Organizations.Should().Equal("Billing Firm LLP", "Client Billing Entity");
        doc.People.Should().BeEmpty();
        Catalogue("sprk_matter").SelectFields.Should().NotContain("outsidecounsel", "a column missing from the solution would fail the whole page")
            .And.NotContain("billingcontact");
    }

    [Theory]
    [InlineData("sprk_matter", "sprk_matterid", "sprk_mattername")]
    [InlineData("sprk_project", "sprk_projectid", "sprk_projectname")]
    public void MapToSearchDocument_MatterAndProject_TakeEverySixPeopleAndFourOrganizationsInColumnOrder(string recordType, string idField, string nameField)
    {
        var record = new JsonObject { [idField] = "r-1", [nameField] = "Name", ["modifiedon"] = "2026-05-17T09:00:00Z" };
        var config = Catalogue(recordType);
        var people = new[]
        {
            "assignedattorney1", "assignedattorney2", "assignedparalegal1", "assignedparalegal2", "assignedtointernal", "assignedtoexternal",
        };
        var organizations = new[] { "assignedlawfirm1", "assignedlawfirm2", "billingfirm", "billingresponsible" };
        foreach (var column in people.Concat(organizations))
        {
            record[$"_sprk_{column}_value"] = Guid.NewGuid().ToString();
            record[$"_sprk_{column}_value{Fv}"] = $"Name of {column}";
        }

        var doc = RecordSyncJob.MapToSearchDocument(JsonDocument.Parse(record.ToJsonString()).RootElement, config);

        doc.People.Should().Equal(people.Select(c => $"Name of {c}"));
        doc.Organizations.Should().Equal(organizations.Select(c => $"Name of {c}"));
        config.PersonLookups.Should().Equal(people.Select(c => $"_sprk_{c}_value"));
        config.OrganizationLookups.Should().Equal(organizations.Select(c => $"_sprk_{c}_value"));
    }

    [Theory]
    [InlineData("sprk_matter")]
    [InlineData("sprk_project")]
    public void MapToSearchDocument_MatterOrProjectWithEmptyLookups_HasEmptyListsAndIsStillIndexed(string recordType)
    {
        // Dataverse answers an unset lookup as null and sends no annotation for it.
        var idField = Catalogue(recordType).IdField;
        var doc = Map(recordType, $$"""
            {
                "{{idField}}": "r-3", "modifiedon": "2026-05-17T09:00:00Z",
                "_sprk_assignedlawfirm1_value": null, "_sprk_assignedattorney1_value": null, "_sprk_billingfirm_value": null
            }
            """);

        doc.Organizations.Should().BeEmpty();
        doc.People.Should().BeEmpty();
        doc.Id.Should().Be($"{recordType}_r-3", "a record with no party is still indexed");
    }

    [Fact]
    public void MapToSearchDocument_LookupWithoutAFormattedValue_AddsNoName()
    {
        // A request that did not ask for annotations (or a lookup row without a name) gives the id only; an id is never indexed as a name.
        var doc = Map("sprk_matter", """
            { "sprk_matterid": "m-4", "modifiedon": "2026-05-17T09:00:00Z", "_sprk_assignedlawfirm1_value": "11111111-0000-4000-8000-000000000001", "_sprk_assignedattorney1_value": "22222222-0000-4000-8000-000000000001" }
            """);

        doc.Organizations.Should().BeEmpty();
        doc.People.Should().BeEmpty();
    }

    [Fact]
    public void MapToSearchDocument_SameNameOnTwoLookups_IsKeptOnceIgnoringCase_FirstSpellingWins()
    {
        var doc = Map("sprk_matter", $$"""
            {
                "sprk_matterid": "m-5", "modifiedon": "2026-05-17T09:00:00Z",
                "_sprk_assignedattorney1_value": "22222222-0000-4000-8000-000000000001", "_sprk_assignedattorney1_value{{Fv}}": "Jane Doe",
                "_sprk_assignedattorney2_value": "22222222-0000-4000-8000-000000000002", "_sprk_assignedattorney2_value{{Fv}}": "jane doe",
                "_sprk_assignedparalegal1_value": "22222222-0000-4000-8000-000000000003", "_sprk_assignedparalegal1_value{{Fv}}": "  John Roe ",
                "_sprk_assignedlawfirm1_value": "11111111-0000-4000-8000-000000000001", "_sprk_assignedlawfirm1_value{{Fv}}": "Acme LLP",
                "_sprk_assignedlawfirm2_value": "11111111-0000-4000-8000-000000000002", "_sprk_assignedlawfirm2_value{{Fv}}": "ACME LLP",
                "_sprk_billingfirm_value": "11111111-0000-4000-8000-000000000003", "_sprk_billingfirm_value{{Fv}}": "Acme LLP"
            }
            """);

        doc.People.Should().Equal("Jane Doe", "John Roe");
        doc.Organizations.Should().Equal("Acme LLP");
    }

    [Fact]
    public void MapToSearchDocument_NameWithAComma_IsNotSplit()
    {
        var doc = Map("sprk_invoice", $$"""
            { "sprk_invoiceid": "i-0", "modifiedon": "2026-05-17T09:00:00Z", "_sprk_vendororg_value": "33333333-0000-4000-8000-000000000001", "_sprk_vendororg_value{{Fv}}": "Acme, Inc." }
            """);

        doc.Organizations.Should().Equal("Acme, Inc.");
    }

    [Fact]
    public void MapToSearchDocument_Invoice_VendorOrgIsAnOrganization_CreatorIsNotAPerson()
    {
        var doc = Map("sprk_invoice", $$"""
            {
                "sprk_invoiceid": "i-1", "sprk_name": "INV-1", "modifiedon": "2026-05-17T09:00:00Z",
                "_sprk_vendororg_value": "33333333-0000-4000-8000-000000000001", "_sprk_vendororg_value{{Fv}}": "Vendor Co",
                "_sprk_createdbyperson_value": "44444444-0000-4000-8000-000000000001", "_sprk_createdbyperson_value{{Fv}}": "Internal Requester"
            }
            """);

        doc.Organizations.Should().Equal("Vendor Co");
        doc.People.Should().BeEmpty("sprk_createdbyperson is a systemuser, not a person here");
        Catalogue("sprk_invoice").SelectFields.Should().Contain("_sprk_vendororg_value").And.NotContain("createdbyperson");
    }

    [Fact]
    public void MapToSearchDocument_Contact_OwnOrganizationIsAnOrganization_ParentCustomerIsIgnored_PeopleEmpty()
    {
        var doc = Map("contact", $$"""
            {
                "contactid": "c-1", "fullname": "Jane Doe", "modifiedon": "2026-05-17T09:00:00Z",
                "_sprk_organization_value": "11111111-0000-4000-8000-000000000001", "_sprk_organization_value{{Fv}}": "Smith & Jones LLP",
                "_parentcustomerid_value": "55555555-0000-4000-8000-000000000001", "_parentcustomerid_value{{Fv}}": "Some Account Inc",
                "_parentcustomerid_value@Microsoft.Dynamics.CRM.lookuplogicalname": "account"
            }
            """);

        doc.Organizations.Should().Equal("Smith & Jones LLP");
        doc.People.Should().BeEmpty();
    }

    [Fact]
    public void MapToSearchDocument_EntityTypeWithNoPartyLookups_Account_HasEmptyLists_EvenIfTheRecordCarriesLookups()
    {
        var config = Catalogue("account");
        config.PersonLookups.Should().BeNullOrEmpty();
        config.OrganizationLookups.Should().BeNullOrEmpty();

        var doc = Map("account", $$"""
            {
                "accountid": "a-1", "name": "Acme Inc", "modifiedon": "2026-05-17T09:00:00Z",
                "_primarycontactid_value": "22222222-0000-4000-8000-000000000001", "_primarycontactid_value{{Fv}}": "Jane Doe",
                "_parentaccountid_value": "55555555-0000-4000-8000-000000000001", "_parentaccountid_value{{Fv}}": "Parent Inc"
            }
            """);

        doc.Organizations.Should().BeEmpty();
        doc.People.Should().BeEmpty();
        doc.Id.Should().Be("account_a-1");
        config.SelectFields.Should().Be("accountid,name,description,accountnumber,modifiedon", "accounts keep syncing as before");
    }

    [Fact]
    public void Catalogue_EveryPartyLookupIsSelected_OnlyAsUnderscoreValueColumns()
    {
        foreach (var entity in RecordSyncJob.Entities)
        {
            var selected = entity.SelectFields.Split(',');
            foreach (var column in (entity.PersonLookups ?? []).Concat(entity.OrganizationLookups ?? []))
            {
                column.Should().MatchRegex("^_[a-z0-9_]+_value$", "the Web API selects a lookup by its _<name>_value form (the raw name 400s)");
                selected.Should().Contain(column, $"{entity.EntityLogicalName} must select every lookup it maps");
            }
        }
    }

    [Fact]
    public async Task SyncEntityAsync_LogsCountsAndIdsOnly_NeverThePartyNames()
    {
        // ADR-015: the names are index content, never log content.
        var logger = new CapturingLogger();
        var job = new TestableRecordSyncJob(
            Mock.Of<IDistributedCache>(),
            Mock.Of<IHttpClientFactory>(),
            Options.Create(DefaultOptions()),
            logger);
        var config = Catalogue("sprk_matter");
        job.DataverseRecordsToReturn =
        [
            JsonDocument.Parse($$"""
                { "sprk_matterid": "m-9", "sprk_mattername": "Matter Nine", "modifiedon": "2026-05-17T09:00:00Z",
                  "_sprk_assignedattorney1_value": "22222222-0000-4000-8000-000000000001", "_sprk_assignedattorney1_value{{Fv}}": "Secret Attorney Name",
                  "_sprk_assignedlawfirm1_value": "11111111-0000-4000-8000-000000000001", "_sprk_assignedlawfirm1_value{{Fv}}": "Secret Firm Name" }
                """).RootElement.Clone(),
        ];

        await job.SyncEntityAsync(config, CancellationToken.None);

        logger.Messages.Should().NotBeEmpty();
        logger.Messages.Should().NotContain(m => m.Contains("Secret Attorney Name") || m.Contains("Secret Firm Name"));
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Data onboarding task 016, owner decision E-5 (2026-12-14): MigrationGuard
    // ─────────────────────────────────────────────────────────────────────────

    private static readonly Guid UnreleasedBatch = Guid.Parse("01600000-0000-4000-8000-0000000e5001");
    private static readonly Guid ReleasedBatch = Guid.Parse("01600000-0000-4000-8000-0000000e5002");
    private static readonly Guid UnreadableBatch = Guid.Parse("01600000-0000-4000-8000-0000000e5003");
    private static readonly Guid PersonlessBatch = Guid.Parse("01600000-0000-4000-8000-0000000e5004");

    private static JsonElement MatterRow(string id, string modifiedOn, Guid? batch) => JsonDocument.Parse(
        $$"""{ "sprk_matterid": "{{id}}", "sprk_mattername": "Matter {{id}}", "modifiedon": "{{modifiedOn}}"{{(batch is { } b ? $", \"_sprk_importbatch_value\": \"{b}\"" : "")}} }""")
        .RootElement.Clone();

    private static (TestableRecordSyncJob Job, Func<DateTimeOffset?> Watermark) GuardedJob(params string[] matterColumns) =>
        GuardedJob(Mock.Of<ILogger<RecordSyncJob>>(), matterColumns);

    private static (TestableRecordSyncJob Job, Func<DateTimeOffset?> Watermark) GuardedJob(ILogger<RecordSyncJob> logger, params string[] matterColumns)
    {
        var entities = new Mock<Spaarke.Dataverse.IGenericEntityService>();
        entities.WithBatch(UnreleasedBatch, Spaarke.Dataverse.Onboarding.ImportBatchStatus.Loaded);
        entities.WithBatch(ReleasedBatch, Spaarke.Dataverse.Onboarding.ImportBatchStatus.Released);
        entities.WithBatch(PersonlessBatch, Spaarke.Dataverse.Onboarding.ImportBatchStatus.Released, withPerson: false);
        entities
            .Setup(e => e.RetrieveAsync(Spaarke.Dataverse.Onboarding.ImportBatchStore.EntityName, UnreadableBatch, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("dataverse is slow"));
        entities.WithColumns("sprk_matter", matterColumns);

        var cache = new Mock<IDistributedCache>();
        byte[]? written = null;
        cache.Setup(c => c.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync((byte[]?)null);
        cache.Setup(c => c.SetAsync(It.IsAny<string>(), It.IsAny<byte[]>(), It.IsAny<DistributedCacheEntryOptions>(), It.IsAny<CancellationToken>()))
             .Callback<string, byte[], DistributedCacheEntryOptions, CancellationToken>((_, data, _, _) => written = data)
             .Returns(Task.CompletedTask);

        var job = new TestableRecordSyncJob(
            cache.Object, Mock.Of<IHttpClientFactory>(), Options.Create(DefaultOptions()), logger,
            TestMigrationGuard.Over(entities.Object));
        return (job, () => written is null ? null : DateTimeOffset.Parse(Encoding.UTF8.GetString(written)));
    }

    [Fact]
    public async Task SyncEntityAsync_ARecordOfAnUnreleasedBatch_IsNotIndexed_AndTheWatermarkStillPassesIt()
    {
        var (job, watermark) = GuardedJob("sprk_importbatch");
        job.DataverseRecordsToReturn =
        [
            MatterRow("m-unreleased", "2026-12-01T09:00:00Z", UnreleasedBatch),
            MatterRow("m-released", "2026-12-02T09:00:00Z", ReleasedBatch),
            MatterRow("m-native", "2026-12-03T09:00:00Z", null),
        ];

        var indexed = await job.SyncEntityAsync(Catalogue("sprk_matter"), CancellationToken.None);

        indexed.Should().Be(2);
        job.UploadedIds.Should().BeEquivalentTo(new[] { "m-released", "m-native" });
        job.QueriedSelects.Should().ContainSingle().Which.Should().EndWith(",_sprk_importbatch_value", "the batch is read with the record");
        watermark().Should().Be(DateTimeOffset.Parse("2026-12-03T09:00:00Z"),
            "E-5: the watermark passes the skipped record; task 062's release resync indexes it, the scheduled sync does not revisit it");
    }

    [Fact]
    public async Task SyncEntityAsync_WhereTheBatchLookupIsAbsent_ItIsNotSelected_AndEveryRecordIsIndexed()
    {
        var (job, _) = GuardedJob(); // task 012 not applied
        job.DataverseRecordsToReturn = [MatterRow("m-1", "2026-12-01T09:00:00Z", null), MatterRow("m-2", "2026-12-02T09:00:00Z", null)];

        var indexed = await job.SyncEntityAsync(Catalogue("sprk_matter"), CancellationToken.None);

        indexed.Should().Be(2);
        job.QueriedSelects.Should().ContainSingle().Which.Should().NotContain("_sprk_importbatch_value",
            "selecting a column the table lacks fails the whole page");
    }

    [Fact]
    public async Task SyncEntityAsync_ARecordWhoseBatchStatusCannotBeRead_IsNotIndexed_AndHoldsTheWatermarkBeforeIt()
    {
        var (job, watermark) = GuardedJob("sprk_importbatch");
        job.DataverseRecordsToReturn =
        [
            MatterRow("m-1", "2026-12-01T09:00:00Z", null),
            MatterRow("m-unreadable", "2026-12-02T09:00:00Z", UnreadableBatch),
            MatterRow("m-3", "2026-12-03T09:00:00Z", null),
        ];

        await job.SyncEntityAsync(Catalogue("sprk_matter"), CancellationToken.None);

        job.UploadedIds.Should().BeEquivalentTo(new[] { "m-1", "m-3" }, "the guard fails closed");
        watermark().Should().Be(DateTimeOffset.Parse("2026-12-01T09:00:00Z"),
            "the next run reads the unreadable record again instead of passing it for good");
    }

    // A person column hidden from the reader looks like an empty one, so the record is read again, as one of an unreadable batch is.
    [Fact]
    public async Task SyncEntityAsync_ARecordWhoseReleasedBatchNamesNoPerson_IsNotIndexed_AndHoldsTheWatermarkBeforeIt()
    {
        var (job, watermark) = GuardedJob("sprk_importbatch");
        job.DataverseRecordsToReturn =
        [
            MatterRow("m-1", "2026-12-01T09:00:00Z", null),
            MatterRow("m-personless", "2026-12-02T09:00:00Z", PersonlessBatch),
            MatterRow("m-3", "2026-12-03T09:00:00Z", null),
        ];

        await job.SyncEntityAsync(Catalogue("sprk_matter"), CancellationToken.None);

        job.UploadedIds.Should().BeEquivalentTo(new[] { "m-1", "m-3" }, "the guard fails closed");
        watermark().Should().Be(DateTimeOffset.Parse("2026-12-01T09:00:00Z"));
    }

    [Fact]
    public async Task SyncEntityAsync_ATypeThatCarriesNoBatchLookup_IsNotGuarded()
    {
        var (job, _) = GuardedJob("sprk_importbatch");
        job.DataverseRecordsToReturn = [JsonDocument.Parse("""{ "accountid": "a-1", "name": "A", "modifiedon": "2026-12-01T09:00:00Z" }""").RootElement.Clone()];

        var indexed = await job.SyncEntityAsync(Catalogue("account"), CancellationToken.None);

        indexed.Should().Be(1);
        job.QueriedSelects.Should().ContainSingle().Which.Should().NotContain("_sprk_importbatch_value", "account is not a landing table");
    }

    // K2 (2026-12-15): a record whose batch status cannot be read is retried by the next run, so the run reports it apart from the
    // records of unreleased batches (which are indexed by 062's release resync, not by the next run).

    [Fact]
    public async Task SyncEntityAsync_CountsTheRecordsWhoseBatchStatusCannotBeRead_ApartFromTheUnreleasedOnes()
    {
        var (job, _) = GuardedJob("sprk_importbatch");
        job.DataverseRecordsToReturn =
        [
            MatterRow("m-unreadable-1", "2026-12-01T09:00:00Z", UnreadableBatch),
            MatterRow("m-unreadable-2", "2026-12-02T09:00:00Z", UnreadableBatch),
            MatterRow("m-unreleased", "2026-12-03T09:00:00Z", UnreleasedBatch),
            MatterRow("m-released", "2026-12-04T09:00:00Z", ReleasedBatch),
            MatterRow("m-personless", "2026-12-05T09:00:00Z", PersonlessBatch),
        ];
        var counts = new RecordSyncCounts();

        var indexed = await job.SyncEntityAsync(Catalogue("sprk_matter"), counts, CancellationToken.None);

        indexed.Should().Be(1);
        counts.UnreadableBatch.Should().Be(2, "only the unreadable-status records are counted: the unreleased one is not");
        counts.BatchPersonMissing.Should().Be(1, "a batch that names no person is counted on its own");
    }

    [Fact]
    public async Task ExecuteAsync_ReportsTheRecordsWhoseBatchStatusCannotBeRead_InTheMessageAndTheResult()
    {
        var (job, _) = GuardedJob("sprk_importbatch");
        job.DataverseRecordsToReturn = [MatterRow("m-unreadable", "2026-12-01T09:00:00Z", UnreadableBatch)];

        var result = await job.ExecuteAsync(
            new Spaarke.Scheduling.JobRunContext(Guid.NewGuid(), "corr", Spaarke.Scheduling.JobRunTrigger.Scheduled, new Dictionary<string, object>()),
            CancellationToken.None);

        result.Success.Should().BeTrue("the guard failing closed is not a fault of the run");
        result.ErrorMessage.Should().Contain("import batch could not be read").And.Contain("the next run reads them again");
        result.ErrorMessage.Should().NotContain("names no person");
        JsonDocument.Parse(result.ResultJson!).RootElement.GetProperty("unreadableBatch").GetInt32().Should().BeGreaterThan(0);
        JsonDocument.Parse(result.ResultJson!).RootElement.GetProperty("batchPersonMissing").GetInt32().Should().Be(0);
    }

    [Fact]
    public async Task ExecuteAsync_ReportsTheRecordsOfABatchThatNamesNoPerson_AsACauseThatDoesNotClearByItself()
    {
        var (job, watermark) = GuardedJob("sprk_importbatch");
        job.DataverseRecordsToReturn = [MatterRow("m-personless", "2026-12-01T09:00:00Z", PersonlessBatch)];

        var result = await job.ExecuteAsync(
            new Spaarke.Scheduling.JobRunContext(Guid.NewGuid(), "corr", Spaarke.Scheduling.JobRunTrigger.Scheduled, new Dictionary<string, object>()),
            CancellationToken.None);

        result.Success.Should().BeTrue("the guard failing closed is not a fault of the run");
        result.ErrorMessage.Should().Contain("names no person who released or rolled it back").And.Contain("does not clear by itself");
        result.ErrorMessage.Should().NotContain("could not be read").And.NotContain("the next run reads them again");
        JsonDocument.Parse(result.ResultJson!).RootElement.GetProperty("batchPersonMissing").GetInt32().Should().BeGreaterThan(0);
        JsonDocument.Parse(result.ResultJson!).RootElement.GetProperty("unreadableBatch").GetInt32().Should().Be(0);
        watermark().Should().NotBe(DateTimeOffset.Parse("2026-12-01T09:00:00Z"), "the watermark is held before the record");
    }

    // The guard caches its answer and then logs nothing, so the job's own line names the batch in every run.
    [Fact]
    public async Task SyncEntityAsync_ABatchThatNamesNoPerson_IsLoggedWithItsCodeAndId_InEveryRun()
    {
        var logger = new CapturingLogger();
        var (job, _) = GuardedJob(logger, "sprk_importbatch");
        job.DataverseRecordsToReturn =
        [
            MatterRow("m-personless-1", "2026-12-01T09:00:00Z", PersonlessBatch),
            MatterRow("m-personless-2", "2026-12-02T09:00:00Z", PersonlessBatch),
            MatterRow("m-unreadable", "2026-12-03T09:00:00Z", UnreadableBatch),
        ];

        await job.SyncEntityAsync(Catalogue("sprk_matter"), CancellationToken.None);
        await job.SyncEntityAsync(Catalogue("sprk_matter"), CancellationToken.None);

        logger.Messages.Where(m => m.Contains(Spaarke.Dataverse.Onboarding.MigrationGuard.BatchPersonMissingCode))
            .Should().HaveCount(2, "one line per batch and run").And.OnlyContain(m => m.Contains(PersonlessBatch.ToString()) && m.Contains(": 2 sprk_matter records"));
        logger.Messages.Should().NotContain(m => m.Contains(UnreadableBatch.ToString()) && m.Contains(Spaarke.Dataverse.Onboarding.MigrationGuard.BatchPersonMissingCode));
    }

    [Fact]
    public async Task ExecuteAsync_WhenEveryBatchStatusIsReadable_HasNoMessage()
    {
        var (job, _) = GuardedJob("sprk_importbatch");
        job.DataverseRecordsToReturn = [MatterRow("m-unreleased", "2026-12-01T09:00:00Z", UnreleasedBatch), MatterRow("m-released", "2026-12-02T09:00:00Z", ReleasedBatch)];

        var result = await job.ExecuteAsync(
            new Spaarke.Scheduling.JobRunContext(Guid.NewGuid(), "corr", Spaarke.Scheduling.JobRunTrigger.Scheduled, new Dictionary<string, object>()),
            CancellationToken.None);

        result.ErrorMessage.Should().BeNull("unreleased records are expected and the next run does not revisit them");
        JsonDocument.Parse(result.ResultJson!).RootElement.GetProperty("unreadableBatch").GetInt32().Should().Be(0);
    }

    private sealed class CapturingLogger : ILogger<RecordSyncJob>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Messages.Add(formatter(state, exception) + (exception?.ToString() ?? string.Empty));
    }

    // ─────────────────────────────────────────────────────────────────────────
    // (h) #3655 — MapToSearchDocument is the one records-index mapper (the admin re-sync calls it too)
    // ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public void MapToSearchDocument_Matter_WritesTenantMatterTypeAndEmptyPrivilegeGroups()
    {
        var json = JsonDocument.Parse("""
            {
                "sprk_matterid": "abc-123",
                "sprk_mattername": "Acme Corp Matter",
                "modifiedon": "2026-05-17T09:00:00Z",
                "_sprk_mattertype_value": "3165E000-0000-4000-8000-0000000000A1"
            }
            """);

        var doc = RecordSyncJob.MapToSearchDocument(json.RootElement, EntityConfigs[0], "tenant-1");

        var wire = JsonNode.Parse(JsonSerializer.Serialize(doc))!.AsObject();
        wire["tenantId"]!.GetValue<string>().Should().Be("tenant-1");
        wire["matterTypeId"]!.GetValue<string>().Should().Be("3165e000-0000-4000-8000-0000000000a1", "the matter type id is written lower-case");
        wire["privilege_group_ids"]!.AsArray().Should().BeEmpty("a records-index row carries the field, empty, so the privilege filter sees it");
    }

    [Fact]
    public void MapToSearchDocument_RecordWithEmptyNameDescriptionAndReference_MapsWithoutThrowing()
    {
        // Dataverse answers an empty column as null (or leaves it out of a $select that does not name it).
        var json = JsonDocument.Parse("""
            {
                "sprk_matterid": "abc-123",
                "sprk_mattername": null,
                "sprk_matterdescription": "",
                "modifiedon": "2026-05-17T09:00:00Z"
            }
            """);

        var act = () => RecordSyncJob.MapToSearchDocument(json.RootElement, EntityConfigs[0], "tenant-1");

        var doc = act.Should().NotThrow().Subject;
        doc.Id.Should().Be("sprk_matter_abc-123");
        doc.RecordName.Should().BeEmpty();
        doc.RecordDescription.Should().BeEmpty();
        doc.ReferenceNumbers.Should().BeEmpty();
        doc.Keywords.Should().BeEmpty();
        doc.MatterTypeId.Should().BeNull("a record with no matter type leaves the field off the wire");
    }

    [Fact]
    public async Task WriteBatchAsync_WhenTheIndexRejectsOneDocument_ReturnsOnlyTheAcceptedCount()
    {
        var handler = new IndexResponseHandler(
            """{"value":[{"key":"a","status":true,"statusCode":201},{"key":"b","status":false,"statusCode":400,"errorMessage":"bad field"}]}""");
        var client = new SearchClient(
            new Uri("https://test.search.windows.net"),
            "spaarke-records-index",
            new AzureKeyCredential("test-key"),
            new SearchClientOptions { Transport = new HttpClientTransport(new HttpClient(handler)), Retry = { MaxRetries = 0 } });

        var accepted = await RecordSyncJob.WriteBatchAsync(
            client,
            new List<RecordSearchDocument> { new() { Id = "a" }, new() { Id = "b" } },
            "sprk_matter",
            Mock.Of<ILogger<RecordSyncJob>>(),
            CancellationToken.None);

        accepted.Should().Be(1, "the rejected document is logged and not counted");
        handler.Requests.Should().ContainSingle().Which.Should().Contain("mergeOrUpload");
    }

    private sealed class IndexResponseHandler(string body) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }


    // ─────────────────────────────────────────────────────────────────────────
    // Convenience — expose EntityConfigs for tests without duplicating config
    // ─────────────────────────────────────────────────────────────────────────

    private static readonly IReadOnlyList<EntityConfig> EntityConfigs =
        new[]
        {
            new EntityConfig(
                "sprk_matter", "sprk_matters", "sprk_matterid", "sprk_mattername",
                "sprk_matterdescription", "sprk_matternumber",
                "sprk_matterid,sprk_mattername,sprk_matterdescription,sprk_matternumber,modifiedon"),
            new EntityConfig(
                "sprk_project", "sprk_projects", "sprk_projectid", "sprk_projectname",
                "sprk_projectdescription", "sprk_projectnumber",
                "sprk_projectid,sprk_projectname,sprk_projectdescription,sprk_projectnumber,modifiedon"),
            new EntityConfig(
                "contact", "contacts", "contactid", "fullname",
                "description", null,
                "contactid,fullname,description,jobtitle,parentcustomerid,modifiedon"),
            new EntityConfig(
                "account", "accounts", "accountid", "name",
                "description", "accountnumber",
                "accountid,name,description,accountnumber,modifiedon"),
        };

    // ─────────────────────────────────────────────────────────────────────────
    // Test data builders
    // ─────────────────────────────────────────────────────────────────────────

    private static List<JsonElement> BuildFakeDataverseRecords(int count)
    {
        var records = new List<JsonElement>();
        var baseTime = new DateTimeOffset(2026, 5, 1, 0, 0, 0, TimeSpan.Zero);

        for (int i = 0; i < count; i++)
        {
            var modifiedOn = baseTime.AddHours(i);
            var jsonStr = string.Format(
                "{{\"sprk_matterid\":\"matter-{0}\",\"sprk_mattername\":\"Matter {0}\"," +
                "\"sprk_matterdescription\":\"Description {0}\"," +
                "\"sprk_matternumber\":\"MAT-{0:D4}\"," +
                "\"modifiedon\":\"{1:O}\"}}",
                i, modifiedOn);
            var json = JsonDocument.Parse(jsonStr);
            records.Add(json.RootElement.Clone());
        }

        return records;
    }

    private static List<RecordSearchDocument> BuildFakeSearchDocuments(int count)
    {
        return Enumerable.Range(0, count)
            .Select(i => new RecordSearchDocument
            {
                Id = $"sprk_matter_matter-{i}",
                RecordType = "sprk_matter",
                RecordName = $"Matter {i}",
                DataverseRecordId = $"matter-{i}",
                DataverseEntityName = "sprk_matter",
                LastModified = DateTimeOffset.UtcNow,
            })
            .ToList();
    }
}

// ─────────────────────────────────────────────────────────────────────────────
// Testable subclass — overrides I/O methods for deterministic unit tests
// ─────────────────────────────────────────────────────────────────────────────

/// <summary>
/// Derives from RecordSyncJob and stubs out external I/O (Dataverse + AI Search)
/// so tests exercise the orchestration logic without real network calls.
/// </summary>
internal sealed class TestableRecordSyncJob : RecordSyncJob
{
    // ── Test inputs ──────────────────────────────────────────────────────────
    public List<JsonElement> DataverseRecordsToReturn { get; set; } = new();
    public bool UploadShouldThrow { get; set; } = false;
    public int UploadFailuresBeforeSuccess { get; set; } = 0;
    public Action? OnUploadCallback { get; set; }

    // ── Test outputs ─────────────────────────────────────────────────────────
    public List<int> UploadCallBatchSizes { get; } = new();
    public List<string> UploadedIds { get; } = new();
    public int UploadAttempts { get; private set; }

    private int _consecutiveUploadFailures = 0;

    public TestableRecordSyncJob(
        IDistributedCache cache,
        IHttpClientFactory factory,
        IOptions<RecordSyncOptions> options,
        ILogger<RecordSyncJob> logger,
        Spaarke.Dataverse.Onboarding.MigrationGuard? migrationGuard = null)
        : base(cache, factory, new ConfigurationBuilder().Build(), options, new DefaultAzureCredential(), TimeProvider.System, logger,
            migrationGuard ?? TestMigrationGuard.Native())
    {
    }

    /// <summary>The select of each Dataverse query the job made (data onboarding task 016: the batch lookup is added where it exists).</summary>
    public List<string> QueriedSelects { get; } = new();

    public override Task<List<JsonElement>> QueryDataverseAsync(
        EntityConfig entity,
        DateTimeOffset watermark,
        CancellationToken ct)
    {
        QueriedSelects.Add(entity.SelectFields);
        return Task.FromResult(DataverseRecordsToReturn);
    }

    /// <summary>
    /// Overrides only the innermost upload call so the base-class retry loop
    /// in UploadBatchWithRetryAsync is exercised end-to-end.
    /// </summary>
    public override Task DoUploadBatchAsync(
        List<RecordSearchDocument> batch,
        string entityType,
        CancellationToken ct)
    {
        UploadAttempts++;
        UploadCallBatchSizes.Add(batch.Count);
        UploadedIds.AddRange(batch.Select(d => d.DataverseRecordId));

        if (UploadShouldThrow)
        {
            throw new InvalidOperationException("Simulated upload failure");
        }

        if (_consecutiveUploadFailures < UploadFailuresBeforeSuccess)
        {
            _consecutiveUploadFailures++;
            throw new RequestFailedException((int)HttpStatusCode.TooManyRequests, "Simulated 429");
        }

        // Invoke cancellation callback (used by the cancellation test), then check token.
        OnUploadCallback?.Invoke();
        ct.ThrowIfCancellationRequested();

        return Task.CompletedTask;
    }

    // Eliminate real delays in retry tests — return zero wait time.
    public override TimeSpan GetRetryDelay(int attempt) => TimeSpan.Zero;

    // Base methods are already public virtual — no re-exposure needed.
    // Tests call ReadWatermarkAsync / WriteWatermarkAsync / SyncEntityAsync directly on this instance.
}
