using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Office;
using Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.OfficeVersionSave;

/// <summary>
/// bff-test-host-sharing-r1 conversion of spaarkeai-word-add-in-r1 task 155: ONE host per test class for the email saves
/// <see cref="EmailFilingSaveHost"/> makes. It replaces the per-test
/// <c>new OfficeVersionSaveTestWebAppFactory(world).WithWebHostBuilder(...)</c> that helper built, and registers, once, every
/// seam that host swapped: the capture and its store (<see cref="OfficeVersionSaveCaptureHost"/>), the reconciled filing, the
/// document owner (<c>UseOwnership</c>), the column probe of <see cref="CoreAncestorResolver"/> (<see cref="ColumnProbe"/>) and the
/// securable registry (<see cref="Securable"/>). <see cref="EmailFilingSaveHost"/> sets them for its test.
/// </summary>
/// <remarks>
/// Every slot is unset before every test (a request before the test arranges its host fails loudly). Where the per-test host kept
/// the registration it inherited (no record-column narrowing, no extra known tables), the helper sets the same default for the
/// test: <c>SecureChildShareWorld.ColumnProbe()</c> and <see cref="DefaultSecurable"/>, the world-backed registry the base host
/// registers. The world, the caches and the ownership double are reset by the base shared mode.
/// </remarks>
public sealed class OfficeVersionSaveEmailFilingHost : OfficeVersionSaveCaptureHost
{
    private ISecurableEntityRegistry? _defaultSecurable;

    public OfficeVersionSaveEmailFilingHost()
    {
        ColumnProbe = SharedHost.CreateSlot<CoreAncestorResolver.EntityColumnProbe>();
        Securable = SharedHost.CreateSlot<ISecurableEntityRegistry>();
    }

    /// <summary>The current test's column probe: the one <see cref="CoreAncestorResolver"/> reads on every call.</summary>
    public Slot<CoreAncestorResolver.EntityColumnProbe> ColumnProbe { get; }

    /// <summary>The current test's securable registry.</summary>
    public Slot<ISecurableEntityRegistry> Securable { get; }

    /// <summary>The registry the base host registers (it reads the current world): the one a test that names no extra table uses.
    /// Known once the host is built.</summary>
    public ISecurableEntityRegistry DefaultSecurable =>
        _defaultSecurable ?? throw new InvalidOperationException("The host is not built yet; create a client first.");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
        {
            // As the per-test host: over the capture's resolver and store, and the REQUEST's caller probe (the base host's, which
            // answers from the current world's filing facts) — not the capture arrangement's probe.
            services.RemoveAll<ReconciledEmailFiling>();
            services.AddScoped(sp => new ReconciledEmailFiling(
                Capture.Current.Resolver, Capture.Current.Communications, sp.GetRequiredService<CallerRecordAccessProbe>(),
                sp.GetRequiredService<SecureChildReconciler>(), sp.GetRequiredService<CoreAncestorRestamper>(),
                NullLogger<ReconciledEmailFiling>.Instance));

            // The base host's resolver, with its column probe read per call from the current test.
            services.RemoveAll<CoreAncestorResolver>();
            services.AddSingleton(sp => new CoreAncestorResolver(
                sp.GetRequiredService<IGenericEntityService>(),
                (table, ct) => ColumnProbe.Current(table, ct),
                sp.GetRequiredService<ILogger<CoreAncestorResolver>>()));

            _defaultSecurable = (ISecurableEntityRegistry)services
                .Last(d => d.ServiceType == typeof(ISecurableEntityRegistry)).ImplementationInstance!;
            services.RemoveAll<ISecurableEntityRegistry>();
            services.AddSingleton(Securable.Proxy);
        });
    }
}
