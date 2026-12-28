using System.Net;
using System.Text;
using Azure.Core;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.PowerPlatform.Dataverse.Client;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Onboarding;
using Sprk.Bff.Api.Services.Ai.Membership;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse;

/// <summary>
/// The interactive reads that select task 012's columns are tolerant of an environment without them (spaarke-data-onboarding-r1
/// task 016, owner decision 2026-12-14): <c>GetDocumentAsync</c> (the SDK client) and the event list / single-event reads (the Web
/// API client). Columns present → selected and mapped; columns absent → left out of the select, no exception, the row maps as "no
/// batch" (the pre-016 behaviour, so MigrationGuard is inert); the metadata probe runs once.
/// </summary>
public sealed class TolerantLandingReadTests
{
    private static readonly Guid DocumentId = Guid.Parse("01600000-0000-4000-8000-0000000000d1");
    private static readonly Guid EventId = Guid.Parse("01600000-0000-4000-8000-0000000000e1");
    private static readonly Guid Batch = Guid.Parse("01600000-0000-4000-8000-000000000b01");

    // ── GetDocumentAsync (SDK client) ────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task GetDocument_ColumnsPresent_SelectsThem_AndMapsBatchAndContentNotMigrated()
    {
        var (sut, org, asked) = DocumentRig(present: ["sprk_importbatch", "sprk_contentnotmigrated"]);
        var row = new Entity("sprk_document", DocumentId)
        {
            ["sprk_documentname"] = "Lease",
            ["sprk_importbatch"] = new EntityReference("sprk_importbatch", Batch),
            ["sprk_contentnotmigrated"] = true,
        };
        var selected = CaptureDocumentSelect(org, row);

        var document = await sut.GetDocumentAsync(DocumentId.ToString());

        selected.Single().Should().Contain("sprk_importbatch").And.Contain("sprk_contentnotmigrated");
        document!.ImportBatchId.Should().Be(Batch);
        document.ContentNotMigrated.Should().BeTrue();
        asked.Should().BeEquivalentTo(["sprk_document.sprk_importbatch", "sprk_document.sprk_contentnotmigrated"]);
    }

    [Fact]
    public async Task GetDocument_ColumnsAbsent_LeavesThemOut_DoesNotThrow_AndMapsAsNoBatch()
    {
        var (sut, org, _) = DocumentRig(present: []);
        var row = new Entity("sprk_document", DocumentId) { ["sprk_documentname"] = "Lease" };
        var selected = CaptureDocumentSelect(org, row);

        var document = await sut.GetDocumentAsync(DocumentId.ToString());

        selected.Single().Should().NotContain("sprk_importbatch").And.NotContain("sprk_contentnotmigrated")
            .And.Contain("sprk_documentname", "the rest of the read is untouched");
        document!.Name.Should().Be("Lease");
        document.ImportBatchId.Should().BeNull("no batch: the pre-016 behaviour, MigrationGuard is inert");
        document.ContentNotMigrated.Should().BeFalse();
    }

    [Fact]
    public async Task GetDocument_OnlyOneOfTheColumnsPresent_SelectsOnlyThatOne()
    {
        var (sut, org, _) = DocumentRig(present: ["sprk_importbatch"]);
        var selected = CaptureDocumentSelect(org, new Entity("sprk_document", DocumentId)
        {
            ["sprk_importbatch"] = new EntityReference("sprk_importbatch", Batch),
        });

        var document = await sut.GetDocumentAsync(DocumentId.ToString());

        selected.Single().Should().Contain("sprk_importbatch").And.NotContain("sprk_contentnotmigrated");
        document!.ImportBatchId.Should().Be(Batch);
    }

    [Fact]
    public async Task GetDocument_TheProbeRunsOncePerProcess_NotOncePerRead()
    {
        var (sut, org, asked) = DocumentRig(present: []);
        CaptureDocumentSelect(org, new Entity("sprk_document", DocumentId));

        await sut.GetDocumentAsync(DocumentId.ToString());
        await sut.GetDocumentAsync(DocumentId.ToString());
        await sut.GetDocumentAsync(DocumentId.ToString());

        asked.Should().HaveCount(2, "one metadata question per guard column, asked once, however many reads follow");
    }

    [Fact]
    public void DocumentReadColumns_AreTheBaseSetPlusWhicheverGuardColumnsTheEnvironmentHas()
    {
        var both = DataverseServiceClientImpl.DocumentReadColumns(MigrationGuard.ColumnsFor(MigrationGuard.DocumentTable));
        var none = DataverseServiceClientImpl.DocumentReadColumns([]);

        both.Should().Contain(["sprk_importbatch", "sprk_contentnotmigrated"]);
        none.Should().NotContain(["sprk_importbatch", "sprk_contentnotmigrated"]);
        both.Except(none).Should().BeEquivalentTo(["sprk_importbatch", "sprk_contentnotmigrated"]);
        none.Should().Contain(["sprk_documentname", "sprk_graphitemid", "sprk_matter"]);
    }

    // ── Event list and single event (Web API client) ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task EventList_ColumnPresent_SelectsIt_AndMapsTheBatch()
    {
        var web = WebRig(importBatchExists: true, batch: Batch);

        var (items, _) = await web.Sut.QueryEventsAsync(top: 10);

        web.EventReadUrls.Single().Should().Contain("_sprk_importbatch_value");
        items.Single().ImportBatchId.Should().Be(Batch);
    }

    [Fact]
    public async Task EventList_ColumnAbsent_LeavesItOut_DoesNotThrow_AndMapsAsNoBatch()
    {
        var web = WebRig(importBatchExists: false, batch: null);

        var (items, count) = await web.Sut.QueryEventsAsync(top: 10);

        web.EventReadUrls.Single().Should().NotContain("_sprk_importbatch_value")
            .And.Contain("sprk_source", "the rest of the select is untouched").And.Contain("modifiedon");
        count.Should().Be(1);
        items.Single().ImportBatchId.Should().BeNull("no batch: the pre-016 behaviour, MigrationGuard is inert");
        items.Single().Name.Should().Be("Filing");
    }

    // MigrationGuard never lets a migrated history event through, so the reactive read (To Do Rules 1 and 3) must not spend its
    // 5000-row window on them. A person's own list (the caller-scoped read) shows them.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EventList_OfTheReactiveRead_LeavesMigratedEventsOut_AndTheCallersListDoesNot(bool importBatchExists)
    {
        const string leftOut = "(sprk_source eq null or sprk_source ne 4)";
        var web = WebRig(importBatchExists, batch: null);

        await web.Sut.QueryEventsAsync(top: 10);
        await web.Sut.QueryEventsAsCallerAsync(Guid.NewGuid(), top: 10);

        web.EventReadUrls.Should().HaveCount(2);
        Uri.UnescapeDataString(web.EventReadUrls[0]).Should().Contain($"$filter={DataverseWebApiService.NoDocketCandidates} and {leftOut}&");
        Uri.UnescapeDataString(web.EventReadUrls[1]).Should().Contain($"$filter={DataverseWebApiService.NoDocketCandidates}&")
            .And.NotContain("sprk_source eq").And.NotContain("sprk_source ne");
    }

    [Fact]
    public async Task SingleEvent_ColumnAbsent_LeavesItOut_AndKeepsTheRemainingExtraColumns()
    {
        var web = WebRig(importBatchExists: false, batch: null);

        var item = await web.Sut.GetEventAsync(EventId);

        web.EventReadUrls.Single().Should().NotContain("_sprk_importbatch_value").And.Contain("sprk_remindat");
        item!.ImportBatchId.Should().BeNull();
    }

    [Fact]
    public async Task EventReads_TheProbeRunsOnce_AcrossListAndSingleReads()
    {
        var web = WebRig(importBatchExists: false, batch: null);

        await web.Sut.QueryEventsAsync(top: 10);
        await web.Sut.QueryEventsAsync(top: 10);
        await web.Sut.GetEventAsync(EventId);

        web.MetadataRequests.Should().ContainSingle()
            .Which.Should().Contain("EntityDefinitions(LogicalName='sprk_event')/Attributes(LogicalName='sprk_importbatch')");
    }

    [Fact]
    public async Task EventList_AMetadataFault_SelectsTheColumn_FailClosed()
    {
        var web = WebRig(importBatchExists: true, batch: Batch, metadataStatus: HttpStatusCode.InternalServerError);

        await web.Sut.QueryEventsAsync(top: 10);

        web.EventReadUrls.Single().Should().Contain("_sprk_importbatch_value", "an unknown column set is not an absent one");
    }

    [Fact]
    public void WithoutImportBatchColumn_RemovesOnlyThatColumn_FromBothSelects()
    {
        var list = DataverseWebApiService.WithoutImportBatchColumn(DataverseWebApiService.EventListSelect);
        var single = DataverseWebApiService.WithoutImportBatchColumn(DataverseWebApiService.EventGetSelect);

        list.Should().Be(DataverseWebApiService.EventListSelectBase);
        single.Should().Be(DataverseWebApiService.EventListSelectBase + ",sprk_remindat,sprk_relatedeventtype,sprk_relatedeventoffsettype");
        DataverseWebApiService.EventListSelect.Split(',').Should().Contain("_sprk_importbatch_value");
    }

    // ── rigs ─────────────────────────────────────────────────────────────────────────────────────────────────────

    private static List<string[]> CaptureDocumentSelect(Mock<IOrganizationServiceAsync2> org, Entity row)
    {
        var selected = new List<string[]>();
        org.Setup(o => o.RetrieveAsync("sprk_document", DocumentId, It.IsAny<ColumnSet>(), It.IsAny<CancellationToken>()))
            .Returns((string _, Guid _, ColumnSet columns, CancellationToken _) =>
            {
                selected.Add(columns.Columns.ToArray());
                return Task.FromResult(row);
            });
        return selected;
    }

    private static (ProbedClient Sut, Mock<IOrganizationServiceAsync2> Org, List<string> Asked) DocumentRig(string[] present)
    {
        var org = new Mock<IOrganizationServiceAsync2>(MockBehavior.Strict);
        var asked = new List<string>();
        var sut = new ProbedClient(present, asked) { OrganizationServiceOverride = org.Object };
        return (sut, org, asked);
    }

    /// <summary>The shipped SDK client with its landing-column metadata question answered in memory (and counted).</summary>
    private sealed class ProbedClient(string[] present, List<string> asked) : DataverseServiceClientImpl(
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Dataverse:ServiceUrl"] = "https://test.crm.dynamics.com",
            ["Graph:ManagedIdentity:Enabled"] = "true",
        }).Build(),
        NullLogger<DataverseServiceClientImpl>.Instance,
        managedIdentityCredential: new NoCredential())
    {
        protected override Task<bool> LandingColumnExistsAsync(string table, string column, CancellationToken ct)
        {
            asked.Add($"{table}.{column}");
            return Task.FromResult(present.Contains(column));
        }
    }

    private static WebRigResult WebRig(bool importBatchExists, Guid? batch, HttpStatusCode? metadataStatus = null)
    {
        var rig = new WebRigResult();
        var handler = new StubHandler(request =>
        {
            var url = request.RequestUri!.PathAndQuery;
            if (url.Contains("EntityDefinitions", StringComparison.Ordinal))
            {
                rig.MetadataRequests.Add(Uri.UnescapeDataString(url));
                return new HttpResponseMessage(metadataStatus ?? (importBatchExists ? HttpStatusCode.OK : HttpStatusCode.NotFound))
                {
                    Content = new StringContent("{\"LogicalName\":\"sprk_importbatch\"}", Encoding.UTF8, "application/json"),
                };
            }

            rig.EventReadUrls.Add(Uri.UnescapeDataString(url));
            var row = $$"""
                {"sprk_eventid":"{{EventId}}","sprk_eventname":"Filing","statecode":0,"statuscode":1,"sprk_duedate":"2026-12-20",
                 "createdon":"2026-12-01T09:30:00Z","modifiedon":"2026-12-01T09:30:00Z"
                 {{(batch is { } b ? $",\"_sprk_importbatch_value\":\"{b}\"" : string.Empty)}} }
                """;
            var body = url.Contains("sprk_events(", StringComparison.Ordinal) ? row : $$"""{"@odata.count":1,"value":[{{row}}]}""";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        });

        rig.Sut = new OfflineWebService(handler);
        return rig;
    }

    private sealed class WebRigResult
    {
        public DataverseWebApiService Sut { get; set; } = null!;

        public List<string> EventReadUrls { get; } = [];

        public List<string> MetadataRequests { get; } = [];
    }

    private sealed class OfflineWebService(HttpMessageHandler handler) : DataverseWebApiService(
        new HttpClient(handler),
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Dataverse:ServiceUrl"] = "https://test.crm.dynamics.com",
        }).Build(),
        NullLogger<DataverseWebApiService>.Instance,
        new NullMembershipCacheInvalidator(NullLogger<NullMembershipCacheInvalidator>.Instance),
        confidentialClients: null,
        credential: new NoCredential());

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }

    private sealed class NoCredential : TokenCredential
    {
        private static readonly AccessToken Token = new("test-token", DateTimeOffset.MaxValue);

        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) => Token;

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) => new(Token);
    }
}
