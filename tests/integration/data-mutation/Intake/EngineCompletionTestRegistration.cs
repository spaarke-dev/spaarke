using Microsoft.Extensions.DependencyInjection;
using Sprk.Bff.Api.Services.Intake.Engine;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;

/// <summary>
/// Test registration of intake's completion handler as production registers it (<c>JobProcessingModule</c>): the concrete scoped type and its
/// claim (segment, redline). <see cref="IntakeEngineCompletionProcessor"/> has no fallback: a test host that registers the handler without
/// its claim fails at startup, so every processor test setup goes through here.
/// </summary>
internal static class EngineCompletionTestRegistration
{
    /// <summary>Registers <see cref="IntakeEngineCompletionJobHandler"/> built by <paramref name="factory"/>, and its claim.</summary>
    public static IServiceCollection AddIntakeEngineCompletionHandler(
        this IServiceCollection services, Func<IServiceProvider, IntakeEngineCompletionJobHandler> factory)
    {
        services.AddScoped(factory);
        return services.ClaimEngineCompletions<IntakeEngineCompletionJobHandler>(IntakeEngineOperations.Segment, IntakeEngineOperations.Redline);
    }

    /// <summary>Registers <see cref="IntakeEngineCompletionJobHandler"/> by type (its dependencies come from the container), and its claim.</summary>
    public static IServiceCollection AddIntakeEngineCompletionHandler(this IServiceCollection services)
    {
        services.AddScoped<IntakeEngineCompletionJobHandler>();
        return services.ClaimEngineCompletions<IntakeEngineCompletionJobHandler>(IntakeEngineOperations.Segment, IntakeEngineOperations.Redline);
    }
}
