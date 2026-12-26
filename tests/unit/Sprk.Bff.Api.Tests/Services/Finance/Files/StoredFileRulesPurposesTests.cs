using System.Net;
using System.Text;
using Azure;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Spaarke.Dataverse;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Services.Finance;
using Sprk.Bff.Api.Services.Finance.Files;
using Sprk.Bff.Api.Tests.Finance.Files;
using Xunit;
using Host = Sprk.Bff.Api.Tests.Api.Finance.StoredFileEndpointsTests.Host;

namespace Sprk.Bff.Api.Tests.Services.Finance.Files;

/// <summary>
/// The rules engine's two Stored File purposes (spaarke-rules-engine-r1 tasks 210 and 303; reviewed by ebilling-r1): a rules release
/// bundle (parent <c>sprk_ruleset</c>) and a rules simulation report (parent <c>sprk_rulesimulation</c>), both in the container
/// <c>rules-files</c>. The schema knows them, the create path accepts only the right parent, the reconcile job reconciles them, and the
/// eBilling content route never serves them.
/// </summary>
public sealed class StoredFileRulesPurposesTests
{
    private static readonly byte[] Json = Encoding.UTF8.GetBytes("{\"bundleFormat\":\"1.0\"}");
    private static readonly StoredFileParent RuleSet = new(StoredFileParentKind.RuleSet, Guid.Parse("20000000-0000-4000-8000-0000000000a1"));
    private static readonly StoredFileParent Simulation = new(StoredFileParentKind.RuleSimulation, Guid.Parse("20000000-0000-4000-8000-0000000000a2"));

    // ---------------------------------------------------------------------------------------------------------------------------
    // The schema
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact(DisplayName = "Schema: the two purposes keep the values agreed with 303 and onboarding (100000005 and 100000006; 100000004 is onboarding's)")]
    public void PurposeValues_ArePinned()
    {
        ((int)StoredFilePurpose.RulesReleaseBundle).Should().Be(100000005);
        ((int)StoredFilePurpose.RulesSimulationReport).Should().Be(100000006);
        // Merged with spaarke-data-onboarding-r1 (2026-12-13): 100000004 is now onboarding's Import report, not a rules purpose.
        ((int)StoredFilePurpose.ImportReport).Should().Be(100000004);
    }

    [Fact(DisplayName = "Schema: each purpose has its parent kind, table, entity set and the rules container")]
    public void PurposeParentsAndContainer()
    {
        StoredFileSchema.ParentKindOf(StoredFilePurpose.RulesReleaseBundle).Should().Be(StoredFileParentKind.RuleSet);
        StoredFileSchema.ParentKindOf(StoredFilePurpose.RulesSimulationReport).Should().Be(StoredFileParentKind.RuleSimulation);
        StoredFileSchema.TableOf(StoredFileParentKind.RuleSet).Should().Be("sprk_ruleset");
        StoredFileSchema.TableOf(StoredFileParentKind.RuleSimulation).Should().Be("sprk_rulesimulation");
        StoredFileSchema.EntitySetOf(StoredFileParentKind.RuleSet).Should().Be("sprk_rulesets");
        StoredFileSchema.EntitySetOf(StoredFileParentKind.RuleSimulation).Should().Be("sprk_rulesimulations");
        StoredFileSchema.ContainerOf(StoredFilePurpose.RulesReleaseBundle).Should().Be("rules-files");
        StoredFileSchema.ContainerOf(StoredFilePurpose.RulesSimulationReport).Should().Be("rules-files");
    }

    [Fact(DisplayName = "Schema (closed set): every purpose has a parent kind and a container, every container is in Containers once, and every parent kind has a lookup column")]
    public void EveryPurposeAndParentKind_IsCovered()
    {
        foreach (var purpose in Enum.GetValues<StoredFilePurpose>())
        {
            StoredFileSchema.Containers.Should().Contain(StoredFileSchema.ContainerOf(purpose));
            StoredFileSchema.ParentLookups.Should().Contain(StoredFileSchema.TableOf(StoredFileSchema.ParentKindOf(purpose)));
        }

        StoredFileSchema.Containers.Should().OnlyHaveUniqueItems().And.Contain("rules-files").And.HaveCount(5); // with onboarding-reports (spaarke-data-onboarding-r1)
        foreach (var kind in Enum.GetValues<StoredFileParentKind>())
        {
            var table = StoredFileSchema.TableOf(kind);
            StoredFileSchema.ParentLookups.Should().Contain(table);
            StoredFileSchema.ReadColumns.Should().Contain(table, "a row read asks for every parent lookup, or a rules file reads as parentless");
            StoredFileSchema.TryKindOfTable(table, out var back).Should().BeTrue();
            back.Should().Be(kind);
        }

        StoredFileSchema.TryKindOfTable("sprk_matter", out _).Should().BeFalse();
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // The create path
    // ---------------------------------------------------------------------------------------------------------------------------

    [Theory(DisplayName = "Create: a rules file is created in rules-files under its own parent, never firm-visible; the row's lookup is the rule set or simulation")]
    [InlineData(StoredFilePurpose.RulesReleaseBundle, StoredFileParentKind.RuleSet)]
    [InlineData(StoredFilePurpose.RulesSimulationReport, StoredFileParentKind.RuleSimulation)]
    public async Task CreateForApp_RulesFile_IsCreated(StoredFilePurpose purpose, StoredFileParentKind kind)
    {
        var rig = new StoredFileRig();
        var parent = kind == StoredFileParentKind.RuleSet ? RuleSet : Simulation;
        var file = Guid.NewGuid();

        var result = await rig.Service.CreateForAppAsync(
            new StoredFileRowSpec { FileId = file, Purpose = purpose, Parent = parent, Name = "bundle.json", ContentType = "application/json" },
            new MemoryStream(Json), requestedBy: Guid.NewGuid(), CancellationToken.None);

        result.IsCreated.Should().BeTrue();
        rig.Gateway.Names.Should().ContainSingle().Which.Container.Should().Be("rules-files");
        var row = rig.Dataverse.Rows[file];
        row.GetAttributeValue<Microsoft.Xrm.Sdk.EntityReference>(parent.Table).Id.Should().Be(parent.Id);
        row.GetAttributeValue<bool>(StoredFileSchema.FirmVisible).Should().BeFalse();
        row.GetAttributeValue<Microsoft.Xrm.Sdk.OptionSetValue>(StoredFileSchema.Status).Value.Should().Be((int)StoredFileStatus.Servable);
    }

    [Theory(DisplayName = "Create (negative): a rules file under another purpose's parent kind is refused, with no blob and no row")]
    [InlineData(StoredFilePurpose.RulesReleaseBundle, StoredFileParentKind.Invoice)]
    [InlineData(StoredFilePurpose.RulesReleaseBundle, StoredFileParentKind.RuleSimulation)]
    [InlineData(StoredFilePurpose.RulesSimulationReport, StoredFileParentKind.RuleSet)]
    [InlineData(StoredFilePurpose.InvoiceSupportingFile, StoredFileParentKind.RuleSet)]
    public async Task CreateForApp_WrongParentKind_Refused(StoredFilePurpose purpose, StoredFileParentKind kind)
    {
        var rig = new StoredFileRig();

        var result = await rig.Service.CreateForAppAsync(
            new StoredFileRowSpec { FileId = Guid.NewGuid(), Purpose = purpose, Parent = new StoredFileParent(kind, Guid.NewGuid()), Name = "x.json", ContentType = "application/json" },
            new MemoryStream(Json), requestedBy: Guid.NewGuid(), CancellationToken.None);

        result.IsCreated.Should().BeFalse();
        rig.Gateway.Names.Should().BeEmpty();
        rig.Dataverse.Rows.Should().BeEmpty();
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // The reconcile job
    // ---------------------------------------------------------------------------------------------------------------------------

    [Theory(DisplayName = "Reconcile: a rules file whose rule set or simulation is gone is deleted with its blob; a live one is kept (before: parentless, never reconciled)")]
    [InlineData(StoredFilePurpose.RulesReleaseBundle, StoredFileParentKind.RuleSet)]
    [InlineData(StoredFilePurpose.RulesSimulationReport, StoredFileParentKind.RuleSimulation)]
    public async Task Reconcile_ParentGone_DeletedAndLiveKept(StoredFilePurpose purpose, StoredFileParentKind kind)
    {
        var h = new ReconcileHarness();
        var gone = new StoredFileParent(kind, Guid.NewGuid());
        var live = new StoredFileParent(kind, Guid.NewGuid());
        var doomed = Guid.NewGuid();
        var kept = Guid.NewGuid();
        h.Rig.SeedFile(doomed, gone, Json, purpose: purpose, contentType: "application/json");
        h.Rig.SeedFile(kept, live, Json, purpose: purpose, contentType: "application/json");
        h.Rig.Dataverse.AddOther(live.Table, live.Id);

        await h.RunAsync();

        h.Rig.Dataverse.Rows.Should().NotContainKey(doomed);
        h.Rig.Gateway.Get("rules-files", StoredFileBlobName.Build(StoredFileRig.Tenant, gone, doomed)).Should().BeNull();
        h.Rig.Dataverse.Rows.Should().ContainKey(kept);
        h.Rig.Gateway.Get("rules-files", StoredFileBlobName.Build(StoredFileRig.Tenant, live, kept)).Should().NotBeNull();
    }

    [Fact(DisplayName = "Reconcile: a parentless rules row whose PATH's rule set still exists is kept (the null lookups prove nothing); one whose rule set is gone is deleted")]
    public async Task Reconcile_ParentlessRulesRow_ConfirmedByThePath()
    {
        var h = new ReconcileHarness();
        var alive = new StoredFileParent(StoredFileParentKind.RuleSet, Guid.NewGuid());
        var dead = new StoredFileParent(StoredFileParentKind.RuleSet, Guid.NewGuid());
        var keptFile = Guid.NewGuid();
        var doomedFile = Guid.NewGuid();
        h.Rig.SeedFile(keptFile, alive, Json, purpose: StoredFilePurpose.RulesReleaseBundle).Attributes.Remove("sprk_ruleset");
        h.Rig.SeedFile(doomedFile, dead, Json, purpose: StoredFilePurpose.RulesReleaseBundle).Attributes.Remove("sprk_ruleset");
        h.Rig.Dataverse.AddOther("sprk_ruleset", alive.Id);

        await h.RunAsync();

        h.Rig.Dataverse.Rows.Should().ContainKey(keptFile);
        h.Rig.Dataverse.Rows.Should().NotContainKey(doomedFile);
        h.Rig.Dataverse.Calls.Should().Contain($"retrieve sprk_ruleset {alive.Id}", "the path's parent is confirmed by a read of the RULE SET table");
    }

    [Fact(DisplayName = "Reconcile: a row-less blob in rules-files past the grace is deleted (the blob pass lists the rules container)")]
    public async Task Reconcile_RowlessRulesBlob_PastGrace_Deleted()
    {
        var h = new ReconcileHarness();
        var parent = new StoredFileParent(StoredFileParentKind.RuleSet, Guid.NewGuid());
        var path = StoredFileBlobName.Build(StoredFileRig.Tenant, parent, Guid.NewGuid());
        h.Rig.Gateway.Seed("rules-files", path, Json, new Dictionary<string, string> { ["sha256"] = "00", ["environment"] = StoredFileBlobs.TestEnvironment }, lastModified: h.Rig.Gateway.Now);

        await h.RunAsync();

        h.Rig.Gateway.Get("rules-files", path).Should().BeNull();
    }

    [Fact(DisplayName = "Blob listing: a rules container that does not exist yet (its Bicep not deployed) is empty and warned about; the other containers are still listed")]
    public async Task ListAll_MissingContainer_IsEmpty_OthersStillListed()
    {
        var rig = new StoredFileRig();
        var invoice = new StoredFileParent(StoredFileParentKind.Invoice, Guid.NewGuid());
        var file = Guid.NewGuid();
        rig.SeedFile(file, invoice, Json);
        rig.Gateway.BeforeOp = (op, target) =>
        {
            if (op == "list" && target.StartsWith("rules-files/", StringComparison.Ordinal))
            {
                throw new RequestFailedException(404, "The specified container does not exist.", "ContainerNotFound", null);
            }
        };

        var listed = new List<StoredBlobListing>();
        await foreach (var item in rig.Blobs.ListAllAsync(CancellationToken.None))
        {
            listed.Add(item);
        }

        listed.Should().ContainSingle().Which.FileId.Should().Be(file);
    }

    [Fact(DisplayName = "Blob listing (must-fire): any OTHER storage fault in the rules container still propagates; it is never taken for an empty container")]
    public async Task ListAll_OtherFault_Propagates()
    {
        var rig = new StoredFileRig();
        rig.Gateway.BeforeOp = (op, target) =>
        {
            if (op == "list" && target.StartsWith("rules-files/", StringComparison.Ordinal))
            {
                throw new RequestFailedException(503, "Server busy.", "ServerBusy", null);
            }
        };

        var act = async () =>
        {
            await foreach (var _ in rig.Blobs.ListAllAsync(CancellationToken.None))
            {
            }
        };

        await act.Should().ThrowAsync<RequestFailedException>().Where(e => e.ErrorCode == "ServerBusy");
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // The eBilling content route
    // ---------------------------------------------------------------------------------------------------------------------------

    [Theory(DisplayName = "Content route: GET /api/finance/files/{id}/content refuses a rules file with the uniform 404 and no bytes, even for a caller who holds Read on its rule set or simulation")]
    [InlineData(StoredFilePurpose.RulesReleaseBundle, StoredFileParentKind.RuleSet)]
    [InlineData(StoredFilePurpose.RulesSimulationReport, StoredFileParentKind.RuleSimulation)]
    public async Task ContentRoute_RefusesRulesFiles(StoredFilePurpose purpose, StoredFileParentKind kind)
    {
        await using var host = await Host.StartAsync();
        var parent = new StoredFileParent(kind, Guid.NewGuid());
        var file = Guid.NewGuid();
        host.Rig.SeedFile(file, parent, Json, purpose: purpose, contentType: "application/json");
        host.Rig.Probe.Grant(StoredFileSchema.EntitySetOf(kind), parent.Id, AccessRights.Read | AccessRights.Write);

        var response = await host.SendAsync($"/api/finance/files/{file}/content");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await response.Content.ReadAsStringAsync()).Should().NotContain("bundleFormat");
        host.Rig.Gateway.Calls.Should().NotContain(c => c.StartsWith("open", StringComparison.Ordinal), "no byte of a rules file is read for this route");
        host.AuditEvents.Should().BeEmpty();
    }

    [Fact(DisplayName = "Content route (must-not-fire): the same caller still downloads an export file the way the route always has")]
    public async Task ContentRoute_StillServesOtherPurposes()
    {
        await using var host = await Host.StartAsync();
        var batch = new StoredFileParent(StoredFileParentKind.BillingExport, Guid.NewGuid());
        var file = Guid.NewGuid();
        host.Rig.SeedFile(file, batch, Encoding.UTF8.GetBytes("a,b\r\n"), purpose: StoredFilePurpose.ExportFile, contentType: "text/csv");
        host.Rig.Probe.Grant(StoredFileSchema.BillingExportEntitySet, batch.Id, AccessRights.Read);

        var response = await host.SendAsync($"/api/finance/files/{file}/content");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    private sealed class ReconcileHarness
    {
        public ReconcileHarness()
        {
            Rig = new StoredFileRig();
            var clock = new FakeTimeProvider(Rig.Gateway.Now.AddHours(25));
            var services = new ServiceCollection();
            services.AddSingleton(Rig.Dataverse.Service);
            services.AddSingleton(Rig.Dataverse.Columns);
            var provider = services.BuildServiceProvider();
            Job = new StoredFileReconcileJob(
                provider.GetRequiredService<IServiceScopeFactory>(),
                Rig.Blobs,
                Options.Create(new EbillingOptions { Enabled = true, StoredFileReconcileEnabled = true }),
                Options.Create(new FinanceOptions { FileStore = new FinanceFileStoreOptions { OrphanGraceMinutes = 1440, NotServableAlertMinutes = 60 } }),
                clock,
                NullLogger<StoredFileReconcileJob>.Instance);
        }

        public StoredFileRig Rig { get; }

        public StoredFileReconcileJob Job { get; }

        public Task RunAsync() =>
            Job.ExecuteAsync(new JobRunContext(Guid.NewGuid(), "corr-210", JobRunTrigger.Scheduled, new Dictionary<string, object>()), CancellationToken.None);
    }
}
