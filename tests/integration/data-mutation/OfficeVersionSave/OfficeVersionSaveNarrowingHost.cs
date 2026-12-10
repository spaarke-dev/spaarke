using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Sprk.Bff.Api.Tests.AccessControl;
using Sprk.Bff.Api.Tests.Api.Office;
using Sprk.Bff.Api.Tests.Services.Ai.Handlers;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.OfficeVersionSave;

/// <summary>
/// bff-test-host-sharing-r1 task 010: ONE Office version-save host per test class, with the external document narrowing's caller
/// and app-only world stated per test (<see cref="StatedNarrowingCaller"/>). It replaces the per-test
/// <c>new OfficeVersionSaveTestWebAppFactory(world).WithWebHostBuilder(... AddStatedNarrowingCaller(...))</c> of the classes that
/// take it as their class fixture.
/// </summary>
/// <remarks>
/// The narrowing registration is the same one the per-test host made; it reads <see cref="Narrowing"/> on every request, so each
/// test states its own caller mode and app-only world by setting the slot (a fresh <see cref="NarrowingState"/>). The world, the
/// caches and the ownership double are reset by the base shared mode (<see cref="OfficeVersionSaveTestWebAppFactory()"/>).
/// </remarks>
public sealed class OfficeVersionSaveNarrowingHost : OfficeVersionSaveTestWebAppFactory
{
    public OfficeVersionSaveNarrowingHost()
    {
        // Unset before every test: a request made before the test states its caller fails loudly instead of narrowing as the
        // previous test's caller.
        Narrowing = SharedHost.CreateSlot<NarrowingState>();
    }

    /// <summary>The current test's caller mode and app-only world.</summary>
    public Slot<NarrowingState> Narrowing { get; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
            services.AddStatedNarrowingCaller(() => Narrowing.Current.Mode, () => Narrowing.Current.AppOnly));
    }

    /// <summary>What one test states about the narrowing: who the caller is, and what the app-only reads find.</summary>
    public sealed class NarrowingState
    {
        internal AppOnlyDocumentWorld AppOnly { get; } = new();

        public NarrowingCallerMode Mode { get; set; } = NarrowingCallerMode.Internal;
    }
}
