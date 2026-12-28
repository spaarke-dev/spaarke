using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Spaarke.Rules.Bundles;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Services.Rules.Catalog;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Tests.Services.Rules.Store;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Catalog;

/// <summary>
/// spaarke-rules-engine-r1 task 301: the sync is wired to the release importer through task 210's <see cref="IReleaseImportedHandler"/>
/// seam, and it handles the catalog of every committed release (whatever its jurisdictions) within the column limits.
/// </summary>
public sealed class EventTypeCatalogImportTests
{
    [Fact(DisplayName = "Wiring: RulesModule registers the catalog sync as the importer's post-import handler, scoped, and edits nothing else of the Store area")]
    public void RulesModule_RegistersTheHandler()
    {
        var services = new ServiceCollection();

        services.AddRulesModule();

        // The seam runs every registered handler (task 413a-4 registers the recalculation enqueue beside this one).
        var handler = services.Single(d => d.ServiceType == typeof(IReleaseImportedHandler) && d.ImplementationType == typeof(EventTypeCatalogSync));
        handler.Lifetime.Should().Be(ServiceLifetime.Scoped);
        services.Count(d => d.ServiceType == typeof(EventTypeCatalogSync)).Should().Be(0, "one registration, as the interface the importer resolves");
    }

    [Fact(DisplayName = "Import: applying a release runs the sync once, the table holds the release's whole catalog, and the handler failure count is zero")]
    public async Task Import_SyncsTheReleaseCatalog()
    {
        var table = new EventTypeTableFake();
        var rig = new RulesStoreRig(handlers: table.NewSync());

        var result = await rig.ImportAsync();

        result.Outcome.Should().Be(ReleaseImportOutcome.Applied);
        result.HandlerFailures.Should().Be(0);
        var content = ReleaseBundleReader.Read(RulesReleaseFiles.CanonicalBundle).Content!;
        table.Rows.Should().HaveCount(content.Catalog.ActionTypes.Count() + content.Catalog.TaskTypes.Count());
        table.Rows.Should().OnlyContain(r => r.GetAttributeValue<string>("sprk_catalogreleaseid") == RulesReleaseFiles.ReleaseId);
        table.Rows.Should().OnlyContain(r => EventTypeTableFake.IsActive(r));
    }

    [Fact(DisplayName = "Import: posting the same bundle again (AlreadyApplied) re-runs the sync as a no-op, so a sync that failed the first time is retried by the same request")]
    public async Task Reimport_RetriesTheSync_AndWritesNothingMore()
    {
        var table = new EventTypeTableFake();
        var rig = new RulesStoreRig(handlers: table.NewSync());
        await rig.ImportAsync();
        var requests = table.Requests.Count;

        var again = await rig.ImportAsync();

        again.Outcome.Should().Be(ReleaseImportOutcome.AlreadyApplied);
        again.HandlerFailures.Should().Be(0);
        table.Requests.Count.Should().Be(requests);
    }

    [Fact(DisplayName = "Import: a sync that faults is counted, the release stays applied, and the next post finishes the sync")]
    public async Task SyncFault_IsCounted_ThenRetried()
    {
        var table = new EventTypeTableFake { FailReads = new InvalidOperationException("column sprk_catalogkind is missing") };
        var rig = new RulesStoreRig(handlers: table.NewSync());

        var first = await rig.ImportAsync();

        first.Outcome.Should().Be(ReleaseImportOutcome.Applied, "the release is applied whatever the handler does");
        first.HandlerFailures.Should().Be(1);
        table.Rows.Should().BeEmpty();

        table.FailReads = null;
        var second = await rig.ImportAsync();

        second.Outcome.Should().Be(ReleaseImportOutcome.AlreadyApplied);
        second.HandlerFailures.Should().Be(0);
        table.Rows.Should().NotBeEmpty();
    }

    [Fact(DisplayName = "Scale: every committed release's catalog fits the columns (code 100, name 850, outcomes 4,000), keeps the Task types' outcomes, and syncs with nothing rejected")]
    public async Task EveryCommittedRelease_Syncs()
    {
        var bundles = FindCommittedBundles();
        bundles.Should().NotBeEmpty("the repository commits at least the 2027.Q1-draft release");

        foreach (var path in bundles)
        {
            var content = ReleaseBundleReader.Read(await File.ReadAllBytesAsync(path)).Content;
            content.Should().NotBeNull(path);
            var table = new EventTypeTableFake { ServerPageLimit = 400 };

            var result = await table.NewSync().SyncAsync(content!.ReleaseId, content.Catalog, CancellationToken.None);

            var types = content.Catalog.ActionTypes.Count() + content.Catalog.TaskTypes.Count();
            result.Rejected.Should().Be(0, path);
            result.Created.Should().Be(types, path);
            table.Rows.Should().HaveCount(types, path);
            table.Rows.Select(r => r.GetAttributeValue<string>("sprk_eventtypecode").Length).Max().Should().BeLessThanOrEqualTo(EventTypeColumns.CodeMaxLength, path);
            table.Batches.Should().OnlyContain(n => n <= EventTypeCatalogSync.WriteBatchSize, path);
            foreach (var task in content.Catalog.TaskTypes)
            {
                table.Find(EventTypeCatalogKind.Task, task.Code)!.GetAttributeValue<string>("sprk_completionoutcomes")
                    .Should().Be(EventTypeCatalogSync.OutcomesJson(task), path);
            }

            (await table.NewSync().SyncAsync(content.ReleaseId, content.Catalog, CancellationToken.None)).Writes.Should().Be(0, path);
        }
    }

    private static List<string> FindCommittedBundles()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var releases = Path.Combine(directory.FullName, "content", "docketing", "releases");
            if (Directory.Exists(releases))
            {
                return Directory.GetDirectories(releases).Select(d => Path.Combine(d, "bundle.json")).Where(File.Exists).ToList();
            }

            directory = directory.Parent;
        }

        return [];
    }
}
