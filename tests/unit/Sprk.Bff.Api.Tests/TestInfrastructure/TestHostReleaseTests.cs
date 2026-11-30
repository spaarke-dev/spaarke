// CONTROLS for the test-host release (TestHostRelease.cs).
//
// Like TestOutboundNetworkGuardTests, these are controls over test INFRASTRUCTURE, not over product
// behaviour, so they sit beside the release rather than under one of the ADR-038 KEEP paths: the
// release is the subject, and there is no product method to name.

using System.Runtime.CompilerServices;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Sprk.Bff.Api.Tests.TestInfrastructure;

/// <summary>
/// A stopped test host is released from memory (TestHostRelease.cs). Before the release, every
/// host a test started stayed in memory for the rest of the process, about 18 MB each, and the
/// office-scope test legs ran into their time cap as the heap grew.
/// </summary>
public sealed class TestHostReleaseTests
{
    // How long a stopped host may take to finish disposing on its own thread. Generous: a host
    // that is held never gets there, so the wait only bounds the failure, not the pass.
    private static readonly TimeSpan DisposeBudget = TimeSpan.FromSeconds(30);

    private const int MaxCollections = 200;

    [Fact]
    public async Task A_stopped_host_is_collected()
    {
        // The runtime keeps the context of whichever host first looks up the system proxy, once
        // per process. A first host here takes that place if no earlier test did.
        await StartAndStopHost();

        var stopped = await StartAndStopHost();

        // The rest of the host's disposal can still be finishing after the release, so collect
        // until the host is gone, yielding between tries so that disposal can run. Each try is a
        // full collection, so the count bounds the wait without reading a clock.
        for (var attempt = 0; attempt < MaxCollections && stopped.IsAlive; attempt++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            await Task.Yield();
        }

        stopped.IsAlive.Should().BeFalse("nothing may keep a stopped host's services in memory");
    }

    [Fact]
    public async Task Stopping_a_host_releases_its_rate_limiter_and_configuration_files()
    {
        var factory = new CustomWebAppFactory();
        using (var client = factory.CreateClient())
        using (await client.GetAsync("/ping"))
        {
        }

        var release = factory.Services.GetServices<IStartupFilter>().OfType<TestHostRelease>().Single();
        var fileProviders = release.Configuration!.Providers.OfType<FileConfigurationProvider>().ToList();
        factory.Dispose();
        await release.Released.WaitAsync(DisposeBudget);

        release.ReleasedLimiters.Should().ContainSingle(
            "the API's pipeline has one rate-limiting middleware; none found means the framework's names changed");
        release.ReleasedLimiters[0].Invoking(l => l.AttemptAcquire(new DefaultHttpContext()))
            .Should().Throw<ObjectDisposedException>("the limiter's replenish timer stops only when it is disposed");

        fileProviders.Should().NotBeEmpty("the host loads its settings from files");
        release.ReleasedFileProviders.Should().Equal(
            fileProviders,
            (released, loaded) => ReferenceEquals(released, loaded),
            "every configuration file the host watches is released, whichever of them has a provider of its own");
    }

    [Fact]
    public void Client_handlers_have_no_expiry_timer()
    {
        using var factory = new CustomWebAppFactory();
        var options = factory.Services
            .GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<Microsoft.Extensions.Http.HttpClientFactoryOptions>>();

        options.Get("any-client").HandlerLifetime.Should().Be(Timeout.InfiniteTimeSpan);
        options.Get(Microsoft.Extensions.Options.Options.DefaultName).HandlerLifetime.Should().Be(Timeout.InfiniteTimeSpan);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<WeakReference> StartAndStopHost()
    {
        var factory = new CustomWebAppFactory();
        using (var client = factory.CreateClient())
        using (await client.GetAsync("/ping"))
        {
        }

        var release = factory.Services.GetServices<IStartupFilter>().OfType<TestHostRelease>().Single();
        var services = new WeakReference(factory.Services);
        factory.Dispose();
        await release.Released.WaitAsync(DisposeBudget);
        return services;
    }
}
