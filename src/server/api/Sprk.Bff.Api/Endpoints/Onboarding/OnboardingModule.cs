using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Sprk.Bff.Api.Endpoints.Onboarding;

/// <summary>
/// DI composition for the BFF Onboarding surface (task 042 — customer-
/// provisioning-orchestration-r1). Registers:
/// <list type="bullet">
/// <item><see cref="OnboardingOptions"/> bound from the <c>Onboarding</c> config section with fail-fast validation.</item>
/// <item><see cref="HmacSignatureVerifier"/> (singleton — thread-safe, options-driven).</item>
/// <item><see cref="IProvisioningEnqueuer"/> → <see cref="ServiceBusProvisioningEnqueuer"/> (singleton — sends through the shared <see cref="Infrastructure.Auth.ServiceBusSenderCache"/> sender for the L2 queue).</item>
/// </list>
///
/// <para>
/// Fail-fast validation (spec.md NFR-05 + r3 task 061 config-validation
/// classification): <see cref="OnboardingOptions"/> is <b>Tier 1</b> —
/// missing / empty <see cref="OnboardingOptions.HmacSigningKey"/> throws at
/// start-up in deployed envs (Production / Staging / Demo). Development +
/// Testing envs allow empty when <see cref="OnboardingOptions.EnableDevBypass"/>
/// is set OR the section is absent entirely (dev-scaffold parity — unit
/// tests substitute the verifier directly).
/// </para>
///
/// <para>
/// Gate (task 258): everything above applies only when <c>Onboarding:Enabled</c>
/// is true (<see cref="OnboardingOptions.Enabled"/>, default false). No customer
/// stamp enables it — the Model 2 consent callback cannot be served by a stamp —
/// so a stamp neither maps the anonymous route nor needs the signing key.
/// </para>
///
/// <para>
/// Placement Justification (CLAUDE.md §10): the Onboarding folder is a
/// NEW top-level Endpoints/ folder (per ADR-010 endpoint organization).
/// Additions strictly bounded per spec.md ADR-010 row: single endpoint +
/// HMAC verifier + Service Bus enqueuer (~3 registrations total). No new
/// AI dependencies (ADR-013 forcing-function rule).
/// </para>
/// </summary>
public static class OnboardingModule
{
    /// <summary>
    /// Registers the Onboarding surface (H0.5 consent-callback) with the DI container.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <param name="configuration">Root configuration (reads the <c>Onboarding</c> section).</param>
    /// <param name="environment">Host environment — used to decide whether Tier-1 fail-fast applies.</param>
    /// <returns>The same service collection for chaining.</returns>
    public static IServiceCollection AddOnboardingModule(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environment);

        // Task 258: off unless Onboarding:Enabled — no customer stamp can serve the Model 2 consent
        // callback (see OnboardingOptions.Enabled). Off: nothing registered, the route is not mapped
        // (EndpointMappingExtensions checks IsEnabled too), and the signing key is demanded by nobody.
        if (!IsEnabled(configuration))
        {
            return services;
        }

        services
            .AddOptions<OnboardingOptions>()
            .Bind(configuration.GetSection(OnboardingOptions.SectionName))
            .Validate(
                opts =>
                {
                    // Fail-fast in deployed envs when the signing key is missing.
                    // Development + Testing preserve dev-convenience pass-through —
                    // parity with CacheModule §F.2.1 env-name allow-list rule.
                    var isLocalLike = environment.IsDevelopment()
                        || string.Equals(environment.EnvironmentName, "Testing", StringComparison.OrdinalIgnoreCase);
                    if (isLocalLike || opts.EnableDevBypass)
                    {
                        return true;
                    }
                    return !string.IsNullOrEmpty(opts.HmacSigningKey);
                },
                "Onboarding:HmacSigningKey is required in deployed environments (Development/Testing only bypass via " +
                "Onboarding:EnableDevBypass). Bind it via App Service settings + Key Vault reference — see task 042 notes.")
            .ValidateOnStart();

        services.AddSingleton<HmacSignatureVerifier>();

        // Enqueuer — sends through ServiceBusSenderCache (over the ServiceBusClient singleton registered by
        // JobProcessingModule). No new SB client instance; no new connection string; no new NuGet package.
        // The cache owns the sender (thread-safe, long-lived, replaced if closed).
        services.AddSingleton<IProvisioningEnqueuer, ServiceBusProvisioningEnqueuer>();

        return services;
    }

    /// <summary>
    /// True when <c>Onboarding:Enabled</c> is set — the one gate for both the registrations above and the
    /// route mapping (<c>EndpointMappingExtensions</c>), so the two cannot disagree.
    /// </summary>
    public static bool IsEnabled(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return configuration.GetValue<bool>(OnboardingOptions.EnabledConfigKey);
    }
}
