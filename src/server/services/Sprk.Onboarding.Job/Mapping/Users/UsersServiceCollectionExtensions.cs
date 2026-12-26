using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Sprk.Onboarding.Job.Registry;

namespace Sprk.Onboarding.Job.Mapping.Users;

/// <summary>
/// Registers the users map, its function and check, and the owner-answers client (ADR-010: concrete singletons, one feature-module
/// extension, called once from <see cref="OnboardingJobModule.AddOnboardingJob"/>). Nothing here reads or calls until a stage asks.
/// </summary>
public static class UsersServiceCollectionExtensions
{
    public static IServiceCollection AddOnboardingUsers(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddSingleton<UsersMapResolver>();
        services.AddSingleton<UserMapCounts>();
        services.TryAddSingleton<ICustomerUnitRule, MissingCustomerUnitRule>();
        services.AddSingleton<ITransformFunction, UserRefFunction>();
        services.AddSingleton<IValidationCheck, UnresolvedUsersCheck>();

        services.AddOptions<OnboardingBffOptions>().Bind(configuration.GetSection(OnboardingBffOptions.SectionName)); // checked on first use
        // A call can wait in the route's rate-limit queue and then answers its questions one after another.
        services.AddHttpClient(OwnerAnswersClient.HttpClientName, client => client.Timeout = TimeSpan.FromMinutes(5));
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<OwnerAnswersClient>();

        return services;
    }
}
