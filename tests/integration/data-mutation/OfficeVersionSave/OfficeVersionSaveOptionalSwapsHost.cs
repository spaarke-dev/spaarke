using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Office;
using Sprk.Bff.Api.Tests.Api.Office;
using Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.OfficeVersionSave;

/// <summary>
/// bff-test-host-sharing-r1 task 012: ONE Office version-save host per test class, where a test may swap one of four seams for
/// its own double: the caller's record-access probe, the authorization service, the enricher's Graph, or the email capture and
/// filing. It replaces the per-test <c>factory.WithWebHostBuilder(... ConfigureTestServices ...)</c> the email re-save, message-key
/// and sent-date classes made.
/// </summary>
/// <remarks>
/// <para>Each seam is a <see cref="Slot{T}"/>, unset before every test. While it is unset the host registers exactly what the
/// per-test host registered when the test did not swap it (the base factory's probe, the production authorization service, the
/// production enricher, capture and filing). A test that swaps a seam sets the slot in the test, after the saves that must run
/// on the unswapped host, which is the order the per-test derived host gave it.</para>
/// <para>The world, the caches and the ownership double are reset by the base shared mode
/// (<see cref="OfficeVersionSaveTestWebAppFactory()"/>). The capture service was a singleton and is registered scoped here, as in
/// <see cref="OfficeVersionSaveCaptureHost"/>: its only consumer, <c>OfficeService</c>, is scoped.</para>
/// </remarks>
public sealed class OfficeVersionSaveOptionalSwapsHost : OfficeVersionSaveTestWebAppFactory
{
    public OfficeVersionSaveOptionalSwapsHost()
    {
        Probe = SharedHost.CreateSlot<CallerRecordAccessProbe>();
        Authorization = SharedHost.CreateSlot<Spaarke.Core.Auth.IAuthorizationService>();
        EnricherGraph = SharedHost.CreateSlot<IGraphClientFactory>();
        EmailCapture = SharedHost.CreateSlot<EmailCaptureArrangement>();
    }

    /// <summary>The caller's record-access probe for the rest of the test; unset keeps the base factory's.</summary>
    public Slot<CallerRecordAccessProbe> Probe { get; }

    /// <summary>The authorization service for the rest of the test; unset keeps the production one.</summary>
    public Slot<Spaarke.Core.Auth.IAuthorizationService> Authorization { get; }

    /// <summary>The Graph the email enricher reads the mailbox through; unset keeps the production enricher.</summary>
    public Slot<IGraphClientFactory> EnricherGraph { get; }

    /// <summary>The email capture and filing for the rest of the test; unset keeps the production ones.</summary>
    public Slot<EmailCaptureArrangement> EmailCapture { get; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
        {
            // What each seam resolved to without a swap, read from the registrations in place when this runs.
            var defaultProbe = Registered<CallerRecordAccessProbe>(services);
            var defaultAuthorization = Registered<Spaarke.Core.Auth.IAuthorizationService>(services);
            var defaultEnricher = Registered<OfficeEmailEnricher>(services);
            var defaultCapture = Registered<EmailUploadCaptureService>(services);
            var defaultFiling = Registered<ReconciledEmailFiling>(services);

            services.RemoveAll<CallerRecordAccessProbe>();
            services.AddScoped(sp => Probe.IsSet ? Probe.Current : defaultProbe(sp));

            services.RemoveAll<Spaarke.Core.Auth.IAuthorizationService>();
            services.AddScoped(sp => Authorization.IsSet ? Authorization.Current : defaultAuthorization(sp));

            services.RemoveAll<OfficeEmailEnricher>();
            services.AddScoped(sp => EnricherGraph.IsSet
                ? new OfficeEmailEnricher(EnricherGraph.Current, NullLogger<OfficeEmailEnricher>.Instance)
                : defaultEnricher(sp));

            services.RemoveAll<EmailUploadCaptureService>();
            services.AddScoped(sp => EmailCapture.IsSet ? EmailCapture.Current.CaptureService : defaultCapture(sp));

            services.RemoveAll<ReconciledEmailFiling>();
            services.AddScoped(sp => EmailCapture.IsSet
                ? new ReconciledEmailFiling(
                    EmailCapture.Current.Resolver, EmailCapture.Current.Communications, EmailCapture.Current.Probe,
                    sp.GetRequiredService<SecureChildReconciler>(), sp.GetRequiredService<CoreAncestorRestamper>(),
                    NullLogger<ReconciledEmailFiling>.Instance)
                : defaultFiling(sp));
        });
    }

    /// <summary>What one test's email capture and filing are built from.</summary>
    public sealed record EmailCaptureArrangement(
        EmailUploadCaptureService CaptureService,
        IncomingAssociationResolver Resolver,
        IDataverseService Communications,
        CallerRecordAccessProbe Probe);

    /// <summary>Builds <typeparamref name="T"/> as the last registration of it in <paramref name="services"/> would.</summary>
    private static Func<IServiceProvider, T> Registered<T>(IServiceCollection services)
        where T : class
    {
        var descriptor = services.Last(d => d.ServiceType == typeof(T));
        if (descriptor.ImplementationFactory is { } factory)
        {
            return sp => (T)factory(sp);
        }

        if (descriptor.ImplementationInstance is { } instance)
        {
            return _ => (T)instance;
        }

        var implementation = descriptor.ImplementationType ?? typeof(T);
        return sp => (T)ActivatorUtilities.CreateInstance(sp, implementation);
    }
}
