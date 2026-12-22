using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Tests.AccessControl;
using Sprk.Bff.Api.Tests.Services.Ai.Handlers;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;

namespace Sprk.Bff.Api.Tests.Api.Documents;

/// <summary>
/// What one test states about the external document narrowing: who the caller is, and what the app-only reads find (the pair
/// <see cref="StatedNarrowingCaller.AddStatedNarrowingCaller"/> takes). Unlike <c>OfficeVersionSaveNarrowingHost.NarrowingState</c> it takes the
/// world the test has already arranged, because these tests arrange the world first and then pick the caller mode that hides a document.
/// </summary>
public sealed class StatedNarrowing
{
    internal StatedNarrowing(NarrowingCallerMode mode, AppOnlyDocumentWorld world)
    {
        Mode = mode;
        World = world;
    }

    public NarrowingCallerMode Mode { get; }

    internal AppOnlyDocumentWorld World { get; }
}

/// <summary>
/// bff-test-host-sharing-r1 task 031: <see cref="DocumentIdentityTestWebAppFactory"/>'s shared mode for <c>DocumentEmailOwnSlotReadCheckContractTests</c>,
/// whose every test hands the host a caller-rights probe double of its own (the per-test host replaced <see cref="CallerRecordAccessProbe"/> in every
/// one of those tests). So here <see cref="DocumentIdentityTestWebAppFactory.Probe"/> is a strict slot, not the base's optional override: a request that
/// reaches the probe before the test has set it throws <see cref="SlotNotSetException"/> instead of falling back to the host's own fail-closed probe,
/// and no row of that class needs an optional-slot exception.
/// </summary>
/// <remarks>The slot itself is the base's (<c>Use(..)</c> sets it when a probe is given, and every test of the class gives one); only its registration
/// changes. This is the "a host configured differently is a second class fixture" shape, not a start-up case (FR-05).</remarks>
public sealed class DocumentEmailOwnSlotHost : DocumentIdentityTestWebAppFactory
{
    public DocumentEmailOwnSlotHost()
        : base(HostMode.Shared)
    {
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
        {
            // Replace the base's "set, else the host's own" registration with a strict one: unset throws.
            services.RemoveAll<CallerRecordAccessProbe>();
            services.AddScoped(_ => Probe.Current);
        });
    }
}

/// <summary>
/// bff-test-host-sharing-r1 task 031: ONE <c>resolve-email-identity</c> / identity host per test class (the shared mode of
/// <see cref="DocumentIdentityTestWebAppFactory"/>) where a test may state the caller and the app-only world the external document
/// narrowing reads. It replaces the per-test derived host (built with <c>AddStatedNarrowingCaller(...)</c>) of
/// <c>DocumentEmailIdentityContractTests</c> and <c>DocumentEmailIdentityStandaloneAttachmentsContractTests</c>.
/// </summary>
/// <remarks>
/// <para><b><see cref="Narrowing"/> is an optional override, not an ordinary <see cref="Slot{T}"/>.</b> Most tests of these classes never
/// stated a caller: their per-test host kept the registrations the base factory leaves (every document visible, the host's own identity and
/// caller resolvers). So while a test has not set it, each of the three registrations the statement replaces (<see cref="ISystemUserIdentityResolver"/>,
/// <see cref="ICallerSystemUserResolver"/>, <see cref="InternalRouteDocumentNarrowing"/>) answers as it was registered, read from the registered
/// descriptor (<see cref="RegisteredDefault.Of{T}"/>, never a hard-coded double). The statement itself is what
/// <see cref="StatedNarrowingCaller.AddStatedNarrowingCaller"/> registers, built once into a private collection and read at call time; the identity
/// resolver is a singleton, so it forwards through <see cref="CurrentIdentityResolver"/> and consults the slot on every call.</para>
/// <para><b>Rule (conversion-procedure section 2).</b> An optional override is only for a seam the old per-test host left at its default, and a test
/// that sets one must show the swap took effect. The tests that state an external caller do (a hidden document is left out, or the answer is the
/// narrowing's refusal). <c>DocumentEmailIdentityContractTests.ResolveEmail_ThroughAnInternalOnlyCommunication_ForAnInternalCaller_StillResolves</c>
/// states an INTERNAL caller as the must-not-fire control of its external sibling and asserts that nothing was hidden; the host's all-visible
/// default gives that answer as well, so it cannot itself show the swap (listed in the task 031 notes).</para>
/// <para>The base shared mode, the slots and <see cref="Use"/> are those of <see cref="DocumentIdentityTestWebAppFactory"/>; the slot is unset
/// before every test by the begin/end of <see cref="SharedHostTest{TFixture}"/>.</para>
/// </remarks>
public class DocumentEmailIdentityNarrowingHost : DocumentIdentityTestWebAppFactory
{
    public DocumentEmailIdentityNarrowingHost()
        : base(HostMode.Shared)
    {
        Narrowing = SharedHost.CreateSlot<StatedNarrowing>();
    }

    /// <summary>Override: the caller and the app-only world the external document narrowing reads for the rest of the test (unset = the host's own).</summary>
    public Slot<StatedNarrowing> Narrowing { get; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
        {
            // What each seam resolved to without a statement, read from the registrations in place before they are replaced.
            var defaultIdentity = RegisteredDefault.Of<ISystemUserIdentityResolver>(services);
            var defaultCaller = RegisteredDefault.Of<ICallerSystemUserResolver>(services);
            var defaultNarrowing = RegisteredDefault.Of<InternalRouteDocumentNarrowing>(services);

            // What a statement registers (the stated caller and the world), built once and read at call time through the slot.
            var stated = new ServiceCollection();
            stated.AddStatedNarrowingCaller(() => Narrowing.Current.Mode, () => Narrowing.Current.World);
            var statedIdentity = RegisteredDefault.Of<ISystemUserIdentityResolver>(stated);
            var statedCaller = RegisteredDefault.Of<ICallerSystemUserResolver>(stated);
            var statedNarrowing = RegisteredDefault.Of<InternalRouteDocumentNarrowing>(stated);

            services.RemoveAll<ISystemUserIdentityResolver>();
            services.AddSingleton<ISystemUserIdentityResolver>(sp =>
            {
                var registered = new Lazy<ISystemUserIdentityResolver>(() => defaultIdentity(sp));
                return new CurrentIdentityResolver(() => Narrowing.IsSet ? statedIdentity(sp) : registered.Value);
            });

            services.RemoveAll<ICallerSystemUserResolver>();
            services.AddScoped(sp => Narrowing.IsSet ? statedCaller(sp) : defaultCaller(sp));

            services.RemoveAll<InternalRouteDocumentNarrowing>();
            services.AddScoped(sp => Narrowing.IsSet ? statedNarrowing(sp) : defaultNarrowing(sp));
        });
    }

    /// <summary>Forwards each call to the resolver <c>current</c> names at call time.</summary>
    private sealed class CurrentIdentityResolver(Func<ISystemUserIdentityResolver> current) : ISystemUserIdentityResolver
    {
        public Task<string?> ResolveOidAsync(Guid systemUserId, CancellationToken ct = default)
            => current().ResolveOidAsync(systemUserId, ct);

        public Task<Guid?> ResolveSystemUserIdAsync(string oid, CancellationToken ct = default)
            => current().ResolveSystemUserIdAsync(oid, ct);

        public Task<bool> IsExternalAsync(Guid systemUserId, CancellationToken ct = default)
            => current().IsExternalAsync(systemUserId, ct);
    }
}

/// <summary>
/// bff-test-host-sharing-r1 task 031: <see cref="DocumentEmailIdentityNarrowingHost"/> for the classes whose every test hands the host a Dataverse
/// service double of its own (the saved <c>.eml</c>'s children read): <c>DocumentEmailIdentitySavedAttachmentsContractTests</c>, the saved-attachment
/// counts and same-name classes, the standalone-attachments class and the batch class. The per-test host replaced <see cref="IDataverseService"/> in
/// every one of those tests, so <see cref="Dataverse"/> is an ordinary strict <see cref="Slot{T}"/>: a request that reaches it before the test has set
/// it throws <see cref="SlotNotSetException"/> instead of reading the previous test's children.
/// </summary>
public class DocumentEmailIdentityChildrenHost : DocumentEmailIdentityNarrowingHost
{
    public DocumentEmailIdentityChildrenHost()
    {
        Dataverse = SharedHost.CreateSlot<IDataverseService>();
    }

    /// <summary>The Dataverse document service double of the current test (strict: unset throws).</summary>
    public Slot<IDataverseService> Dataverse { get; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IDataverseService>();
            services.AddSingleton(Dataverse.Proxy);
        });
    }
}

/// <summary>
/// bff-test-host-sharing-r1 task 031: <see cref="DocumentEmailIdentityChildrenHost"/> for <c>DocumentEmailIdentitySavedAttachmentsBatchTests</c>, whose
/// every test counts the caller's internal/external lookups with doubles of <see cref="ISystemUserIdentityResolver"/> and
/// <see cref="ICallerSystemUserResolver"/>. The per-test host replaced both in every test, so both are ordinary strict slots. This host does not
/// take a stated narrowing (the two services are the batch test's own doubles): <see cref="DocumentEmailIdentityNarrowingHost.Narrowing"/> is unused here.
/// </summary>
public sealed class DocumentEmailIdentityBatchHost : DocumentEmailIdentityChildrenHost
{
    public DocumentEmailIdentityBatchHost()
    {
        Identity = SharedHost.CreateSlot<ISystemUserIdentityResolver>();
        Caller = SharedHost.CreateSlot<ICallerSystemUserResolver>();
    }

    /// <summary>The caller's internal/external lookup double of the current test (strict: unset throws).</summary>
    public Slot<ISystemUserIdentityResolver> Identity { get; }

    /// <summary>The caller's systemuser resolver double of the current test (strict: unset throws).</summary>
    public Slot<ICallerSystemUserResolver> Caller { get; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<ISystemUserIdentityResolver>();
            services.AddSingleton(Identity.Proxy);

            services.RemoveAll<ICallerSystemUserResolver>();
            services.AddSingleton(Caller.Proxy);
        });
    }
}
