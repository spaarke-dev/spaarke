using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Sprk.Bff.Api.Services.Ai.Membership;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;

namespace Sprk.Bff.Api.Tests.Api.Office;

/// <summary>
/// bff-test-host-sharing-r1 task 021: the shared quick-create host (<see cref="OfficeQuickCreateTestWebAppFactory"/>'s shared mode) for
/// the classes whose tests may give the maker a linked contact: ONE host per class where a test may swap
/// <see cref="IIdentityNormalizationService"/> for its own double. It replaces the per-test
/// <c>factory.WithWebHostBuilder(... services.RemoveAll&lt;IIdentityNormalizationService&gt;() ...)</c> host
/// (<c>WithMakersContact</c>) the Adapter and Fields classes built.
/// </summary>
/// <remarks>
/// <para><b>This is an optional override, not an ordinary <see cref="Slot{T}"/>.</b> An ordinary slot throws when a request reaches it
/// unset. Most tests of these classes never swapped the identity service: their per-test host kept the production one
/// (<c>MembershipModule</c>), and the maker's linked contact is then read through the host's other doubles. So while a test has not
/// called <see cref="WithMakersContact"/>, the host answers with exactly the registration it held before this fixture replaced it,
/// read from the registered descriptor (never a hard-coded double): the descriptor is moved to a keyed registration of the same
/// implementation and lifetime, and the registered service forwards to it. It is a singleton and consults the slot at call time, so
/// a consumer that captured it still sees the current test's choice.</para>
/// <para><b>Rule (conversion-procedure section 2).</b> An optional override is allowed only for a seam the old per-test host left at
/// its default, and every test that sets one must show the swap took effect. Most tests here do: they assert on the contact the swap
/// names (written as the default, dropped with a warning, prefilled). A few swap in a contact (or none) and assert a "no prefill" or
/// "left blank" outcome that the production service would give as well; the old per-test host swapped in the same way and asserted the
/// same, so the conversion keeps them as they were (listed in the task 021 notes).</para>
/// </remarks>
public sealed class OfficeQuickCreateMakersContactHost : OfficeQuickCreateTestWebAppFactory
{
    private const string RegisteredDefaultKey = "quickcreate-registered-identity";

    private readonly Slot<IIdentityNormalizationService> _makersContact;

    public OfficeQuickCreateMakersContactHost()
        : base(HostMode.Shared)
    {
        _makersContact = SharedHost.CreateSlot<IIdentityNormalizationService>();
    }

    /// <summary>
    /// Override for the rest of the test: every user's linked contact is <paramref name="contactId"/> (null = no link). Returns the
    /// host, so a test keeps its <c>var host = WithMakersContact(...)</c> shape.
    /// </summary>
    public OfficeQuickCreateMakersContactHost WithMakersContact(Guid? contactId)
    {
        _makersContact.Set(IdentityNormalizationFixtures.WithContact(contactId).Object);
        return this;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
        {
            // What the host resolved before this: the last registration of the service, moved to a keyed one (same implementation,
            // same lifetime) that the forwarder below falls back to.
            var registered = services.Last(d => d.ServiceType == typeof(IIdentityNormalizationService));
            if (registered.ImplementationType is not { } implementation)
            {
                throw new InvalidOperationException(
                    "IIdentityNormalizationService is no longer registered by implementation type; update OfficeQuickCreateMakersContactHost.");
            }

            services.Remove(registered);
            services.Add(ServiceDescriptor.DescribeKeyed(
                typeof(IIdentityNormalizationService), RegisteredDefaultKey, implementation, registered.Lifetime));
            services.AddSingleton<IIdentityNormalizationService>(sp => new CurrentIdentity(
                () => _makersContact.IsSet ? _makersContact.Current : sp.GetRequiredKeyedService<IIdentityNormalizationService>(RegisteredDefaultKey)));
        });
    }

    /// <summary>Forwards each call to the implementation <c>current</c> names at call time.</summary>
    private sealed class CurrentIdentity(Func<IIdentityNormalizationService> current) : IIdentityNormalizationService
    {
        public Task<Sprk.Bff.Api.Services.Ai.Membership.Models.PersonIdentity> ResolveAsync(Guid systemUserId, CancellationToken ct)
            => current().ResolveAsync(systemUserId, ct);

        public Task InvalidateAsync(Guid systemUserId, CancellationToken ct)
            => current().InvalidateAsync(systemUserId, ct);
    }
}
