using System.Reflection;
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
/// bff-test-host-sharing-r1 tasks 011 and 012: ONE Office version-save host per test class, where a test may swap one of five seams
/// for its own double: the caller's record-access probe, the authorization service, the enricher's Graph, the email capture (with
/// or without the filing built over it) or the communication store. It replaces the per-test
/// <c>factory.WithWebHostBuilder(... ConfigureTestServices ...)</c> the email re-save, message-key, sent-date and
/// <c>OfficeEmailAttachmentsAdd*</c> classes made.
/// </summary>
/// <remarks>
/// <para><b>These are override slots, not ordinary <see cref="Slot{T}"/>s.</b> An ordinary slot (see
/// <see cref="OfficeVersionSaveCaptureHost"/>) throws when a request reaches it unset, so a test cannot run on the previous
/// test's double. Every member here is an <b>override (unset = the host's default registration)</b>: while it is unset the host
/// registers exactly what the old per-test host registered when the test did not swap the seam (the base factory's probe, the
/// production authorization service, enricher, capture, filing, and the host's own <see cref="IDataverseService"/> double as the
/// communication store). The default is read from the registration in place (<see cref="Registered{T}"/>), never hard-coded.</para>
/// <para><b>Rule.</b> Optional slots are only for seams the old per-test host left at their default, and every test that sets
/// one asserts that the swap took effect (a read count, a captured write, a refusal). A seam the old host always replaced belongs
/// on a strict <see cref="Slot{T}"/> host instead. A test sets a slot after the saves that must run on the unswapped host, which
/// is the order the per-test derived host gave it.</para>
/// <para>The world, the caches and the ownership double are reset by the base shared mode
/// (<see cref="OfficeVersionSaveTestWebAppFactory()"/>); the slots are reset by the same begin/end. The capture service was a
/// singleton and is registered scoped here, as in <see cref="OfficeVersionSaveCaptureHost"/>: its only consumer,
/// <c>OfficeService</c>, is scoped. <see cref="Communications"/> is read at call time through a forwarding singleton.</para>
/// </remarks>
public sealed class OfficeVersionSaveOptionalSwapsHost : OfficeVersionSaveTestWebAppFactory
{
    public OfficeVersionSaveOptionalSwapsHost()
    {
        Probe = SharedHost.CreateSlot<CallerRecordAccessProbe>();
        Authorization = SharedHost.CreateSlot<Spaarke.Core.Auth.IAuthorizationService>();
        EnricherGraph = SharedHost.CreateSlot<IGraphClientFactory>();
        EmailCapture = SharedHost.CreateSlot<EmailCaptureArrangement>();
        Communications = SharedHost.CreateSlot<ICommunicationDataverseService>();
    }

    /// <summary>Override: the caller's record-access probe for the rest of the test (unset = the base factory's).</summary>
    public Slot<CallerRecordAccessProbe> Probe { get; }

    /// <summary>Override: the authorization service for the rest of the test (unset = the production one).</summary>
    public Slot<Spaarke.Core.Auth.IAuthorizationService> Authorization { get; }

    /// <summary>Override: the Graph the email enricher reads the mailbox through (unset = the production enricher).</summary>
    public Slot<IGraphClientFactory> EnricherGraph { get; }

    /// <summary>
    /// Override: the email capture for the rest of the test (unset = the production capture service). When the arrangement also
    /// carries the filing parts, the <see cref="ReconciledEmailFiling"/> is built over them too; without them the filing stays
    /// the production one.
    /// </summary>
    public Slot<EmailCaptureArrangement> EmailCapture { get; }

    /// <summary>
    /// Override: the communication store for the rest of the test (unset = the registered default, which is the host's
    /// <see cref="IDataverseService"/> double).
    /// </summary>
    public Slot<ICommunicationDataverseService> Communications { get; }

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
            var defaultCommunications = Registered<ICommunicationDataverseService>(services);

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
            services.AddScoped(sp => EmailCapture.IsSet && EmailCapture.Current.SwapsFiling()
                ? new ReconciledEmailFiling(
                    EmailCapture.Current.Resolver!, EmailCapture.Current.Communications!, EmailCapture.Current.Probe!,
                    sp.GetRequiredService<SecureChildReconciler>(), sp.GetRequiredService<CoreAncestorRestamper>(),
                    NullLogger<ReconciledEmailFiling>.Instance)
                : defaultFiling(sp));

            services.RemoveAll<ICommunicationDataverseService>();
            services.AddSingleton(sp => FallbackForwarder.Over(
                () => Communications.IsSet ? Communications.Current : defaultCommunications(sp)));
        });
    }

    /// <summary>
    /// What one test's email capture (and, optionally, filing) are built from. The capture service alone swaps the capture only;
    /// give <see cref="Resolver"/>, <see cref="Communications"/> and <see cref="Probe"/> (all three) to swap the
    /// <see cref="ReconciledEmailFiling"/> built over them as well.
    /// </summary>
    public sealed record EmailCaptureArrangement(
        EmailUploadCaptureService CaptureService,
        IncomingAssociationResolver? Resolver = null,
        IDataverseService? Communications = null,
        CallerRecordAccessProbe? Probe = null)
    {
        /// <summary>True when the filing parts are all given; throws when only some are, which no per-test host ever built.</summary>
        internal bool SwapsFiling()
        {
            var given = (Resolver is null ? 0 : 1) + (Communications is null ? 0 : 1) + (Probe is null ? 0 : 1);
            return given switch
            {
                0 => false,
                3 => true,
                _ => throw new InvalidOperationException(
                    "An EmailCaptureArrangement swaps the filing only with Resolver, Communications and Probe all given."),
            };
        }
    }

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

    /// <summary>
    /// An <see cref="ICommunicationDataverseService"/> registered once whose every call goes to the implementation
    /// <c>resolve</c> names at call time (<see cref="Slot{T}"/> cannot answer when unset, and here "unset" is the registered default).
    /// </summary>
    private class FallbackForwarder : DispatchProxy
    {
        private Func<ICommunicationDataverseService>? _resolve;

        internal static ICommunicationDataverseService Over(Func<ICommunicationDataverseService> resolve)
        {
            var proxy = Create<ICommunicationDataverseService, FallbackForwarder>();
            ((FallbackForwarder)(object)proxy)._resolve = resolve;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            ArgumentNullException.ThrowIfNull(targetMethod);
            return targetMethod.Invoke(_resolve!(), BindingFlags.DoNotWrapExceptions, binder: null, args, culture: null);
        }
    }
}
