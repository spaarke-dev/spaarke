using Microsoft.Extensions.DependencyInjection;

namespace Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;

/// <summary>
/// What a service resolves to as the host registers it, read from the registration in place. A shared fixture that overrides a
/// service for some tests only (an optional override slot, bff-test-host-sharing-r1 conversion-procedure section 2) falls back to
/// this for the tests that set nothing, never to a hard-coded double. <see cref="Slot{T}"/> itself still throws when unset (FR-03);
/// the fallback is the fixture's, and is built from the descriptor with this helper.
/// </summary>
/// <remarks>
/// Call it from inside <c>ConfigureTestServices</c>, before the fixture removes or replaces the registration it reads: it takes the
/// last descriptor of the service type that is in the collection at that moment.
/// </remarks>
internal static class RegisteredDefault
{
    /// <summary>Builds <typeparamref name="T"/> as the last registration of it in <paramref name="services"/> would.</summary>
    /// <exception cref="InvalidOperationException">No registration of <typeparamref name="T"/> exists in <paramref name="services"/>.</exception>
    internal static Func<IServiceProvider, T> Of<T>(IServiceCollection services)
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
