using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Services.Office;
using Sprk.Bff.Api.Tests.Api.Office;
using Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.OfficeVersionSave;

/// <summary>
/// bff-test-host-sharing-r1 task 011: ONE Office version-save host per test class, with the email enricher's Graph stated per test
/// (<see cref="EnricherGraph"/>). It replaces the per-test
/// <c>new OfficeVersionSaveTestWebAppFactory(world).WithWebHostBuilder(... services.AddScoped(_ => new OfficeEmailEnricher(graph, ...)))</c>
/// of the classes that take it as their class fixture.
/// </summary>
/// <remarks>
/// <see cref="EnricherGraph"/> is unset before every test. A test that sets it gets an enricher over that Graph, exactly as the per-test
/// host registered; a test that does not gets the enricher the host registers by default (built by the container, as before). The
/// world, the caches and the ownership double are reset by the base shared mode (<see cref="OfficeVersionSaveTestWebAppFactory()"/>).
/// The enricher is scoped in the host (<c>OfficeModule</c>), so each request takes the current test's.
/// </remarks>
public sealed class OfficeVersionSaveEnricherHost : OfficeVersionSaveTestWebAppFactory
{
    public OfficeVersionSaveEnricherHost()
    {
        EnricherGraph = SharedHost.CreateSlot<IGraphClientFactory>();
    }

    /// <summary>The Graph the current test's email enricher reads the mailbox through; unset means the host's own enricher.</summary>
    public Slot<IGraphClientFactory> EnricherGraph { get; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
        {
            // The per-test host replaced the enricher only when the test gave a Graph; otherwise it kept the registered one.
            services.RemoveAll<OfficeEmailEnricher>();
            services.AddScoped(sp => EnricherGraph.IsSet
                ? new OfficeEmailEnricher(EnricherGraph.Current, NullLogger<OfficeEmailEnricher>.Instance)
                : ActivatorUtilities.CreateInstance<OfficeEmailEnricher>(sp));
        });
    }
}
