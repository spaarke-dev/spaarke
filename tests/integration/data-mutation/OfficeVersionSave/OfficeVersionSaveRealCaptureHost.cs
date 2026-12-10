using System.Reflection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Tests.Api.Office;
using Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.OfficeVersionSave;

/// <summary>
/// bff-test-host-sharing-r1 task 011: ONE Office version-save host per test class, where a test may run the REAL email capture over a
/// communication double of its own (<see cref="Capture"/>, <see cref="Communications"/>). It replaces the per-test
/// <c>new OfficeVersionSaveTestWebAppFactory(world).WithWebHostBuilder(... EmailUploadCaptureService ... ICommunicationDataverseService ...)</c>
/// of the classes that take it as their class fixture.
/// </summary>
/// <remarks>
/// <para>Both slots are unset before every test. A test that sets them gets the capture service and the communication store it
/// built, exactly as the per-test host registered; a test that does not gets what the host registers by default: the container's
/// <c>EmailUploadCaptureService</c> and the host's own <c>IDataverseService</c> double as the communication store. The world, the
/// caches and the ownership double are reset by the base shared mode (<see cref="OfficeVersionSaveTestWebAppFactory()"/>).</para>
/// <para>The capture service is registered scoped here (it is a singleton in the host, and stateless); its only consumer,
/// <c>OfficeService</c>, is scoped. <see cref="Communications"/> is read at call time through a forwarding singleton.</para>
/// </remarks>
public sealed class OfficeVersionSaveRealCaptureHost : OfficeVersionSaveTestWebAppFactory
{
    public OfficeVersionSaveRealCaptureHost()
    {
        Capture = SharedHost.CreateSlot<EmailUploadCaptureService>();
        Communications = SharedHost.CreateSlot<ICommunicationDataverseService>();
    }

    /// <summary>The current test's email capture; unset means the host's default one.</summary>
    public Slot<EmailUploadCaptureService> Capture { get; }

    /// <summary>The current test's communication store; unset means the host's <c>IDataverseService</c> double.</summary>
    public Slot<ICommunicationDataverseService> Communications { get; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<EmailUploadCaptureService>();
            services.AddScoped(sp => Capture.IsSet ? Capture.Current : ActivatorUtilities.CreateInstance<EmailUploadCaptureService>(sp));

            services.RemoveAll<ICommunicationDataverseService>();
            services.AddSingleton(sp => FallbackForwarder.Over(
                () => Communications.IsSet ? Communications.Current : sp.GetRequiredService<IDataverseService>()));
        });
    }

    /// <summary>
    /// An <see cref="ICommunicationDataverseService"/> registered once whose every call goes to the implementation
    /// <c>resolve</c> names at call time (<see cref="Slot{T}"/> cannot answer when unset, and here "unset" is the default store).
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
