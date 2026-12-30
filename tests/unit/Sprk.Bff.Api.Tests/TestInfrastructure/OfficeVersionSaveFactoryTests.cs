// CONTROLS for the Office version-save test fixture (OfficeVersionSaveTestWebAppFactory).
//
// Like TestHostReleaseTests, these are controls over test INFRASTRUCTURE, not over product behaviour, so they
// sit beside the other test-host controls rather than under one of the ADR-038 KEEP paths.

using System.Net;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Tests.Api.Office;
using Sprk.Bff.Api.Tests.Shared.Office;
using Sprk.Bff.Api.Workers.Office;
using Xunit;

namespace Sprk.Bff.Api.Tests.TestInfrastructure;

/// <summary>
/// Many Office save tests build their host as <c>new OfficeVersionSaveTestWebAppFactory(world).WithWebHostBuilder(...)</c>
/// and dispose only the derived factory. The fixture's stand-in for a finished finalization worker must then act on the
/// derived host, the one that saved, and must not start a host of the outer factory that nothing disposes.
/// </summary>
public sealed class OfficeVersionSaveFactoryTests
{
    private const int MaxCollections = 200;

    [Fact]
    public async Task A_derived_factory_marks_the_finalization_in_the_host_that_saved()
    {
        // Keeps its own host: the assertion is about the host a factory derived with WithWebHostBuilder builds, so that derived host is
        // the subject under test; a shared host throws on WithWebHostBuilder by design.
        var world = new OfficeVersionSaveWorld();
        var (documentId, _) = world.SeedDocument("b!doc-drive", "Brief.docx", MinimalDocx.Create("original"));
        using var factory = new OfficeVersionSaveTestWebAppFactory(world).WithWebHostBuilder(_ => { });

        using (var response = await factory.CreateClient().PostAsJsonAsync(
                   "/api/office/save", OfficeVersionSaveWorld.VersionSave(documentId, MinimalDocx.Create("second draft"))))
        {
            response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        }

        var messageKey = world.FinalizationMessageKeys.Should().ContainSingle().Subject;
        var mark = await factory.Services.GetRequiredService<ITenantCache>().GetAsync<string>(
            UploadFinalizationWorker.TenantIdForCache(factory.Services.GetRequiredService<IConfiguration>()),
            UploadFinalizationWorker.ProcessedMarkResource,
            messageKey,
            UploadFinalizationWorker.ProcessedMarkVersion);

        mark.Should().NotBeNull("the worker is taken to have finished in the host whose save queued it, where a re-save reads the mark");
    }

    [Fact]
    public async Task A_stopped_derived_host_is_collected()
    {
        // Keeps its own host: the assertion is that a derived host, once stopped, is collected, so the test builds and disposes its own
        // hosts (SaveThroughADerivedHostAndStopIt); a host shared by the class is never stopped between tests.
        // A first host takes the per-process places some framework caches keep (see TestHostReleaseTests).
        await SaveThroughADerivedHostAndStopIt();

        var stopped = await SaveThroughADerivedHostAndStopIt();

        for (var attempt = 0; attempt < MaxCollections && stopped.IsAlive; attempt++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            await Task.Yield();
        }

        stopped.IsAlive.Should().BeFalse("nothing may keep a stopped host's services in memory");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<WeakReference> SaveThroughADerivedHostAndStopIt()
    {
        // Keeps its own host: the helper behind A_stopped_derived_host_is_collected (see there).
        var world = new OfficeVersionSaveWorld();
        var (documentId, _) = world.SeedDocument("b!doc-drive", "Brief.docx", MinimalDocx.Create("original"));
        var factory = new OfficeVersionSaveTestWebAppFactory(world).WithWebHostBuilder(_ => { });
        using (var client = factory.CreateClient())
        using (var response = await client.PostAsJsonAsync(
                   "/api/office/save", OfficeVersionSaveWorld.VersionSave(documentId, MinimalDocx.Create("second draft"))))
        {
            response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        }

        world.FinalizationMessageKeys.Should().ContainSingle("the save queued its finalization, which is what the fixture marks");
        var release = factory.Services.GetServices<Microsoft.AspNetCore.Hosting.IStartupFilter>().OfType<TestHostRelease>().Single();
        var services = new WeakReference(factory.Services);
        factory.Dispose();
        await release.Released.WaitAsync(TimeSpan.FromSeconds(30));
        return services;
    }
}
