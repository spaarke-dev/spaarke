using System.Text.RegularExpressions;
using Azure.Core;
using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Spaarke.Contracts.Onboarding;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Onboarding;

namespace Sprk.Onboarding.Job.Signals;

/// <summary>
/// Settings of the job's batch signal sender (spaarke-data-onboarding-r1 task 063), section <c>OnboardingSignals</c>
/// (environment <c>OnboardingSignals__FullyQualifiedNamespace</c>, <c>OnboardingSignals__QueueName</c>, set by the job's Bicep module). Identifiers
/// only: the namespace host name and the queue name; there is no key, connection string or SAS (ADR-028).
/// </summary>
internal sealed class OnboardingSignalOptions
{
    /// <summary>The configuration section.</summary>
    public const string SectionName = "OnboardingSignals";

    /// <summary>The stamp's Service Bus namespace, for example <c>spaarke-acme-prod-sbus.servicebus.windows.net</c>.</summary>
    public string? FullyQualifiedNamespace { get; set; }

    /// <summary>The queue the signals go to; the contract's name by default.</summary>
    public string QueueName { get; set; } = ImportBatchSignalContract.QueueName;
}

/// <summary>Validates <see cref="OnboardingSignalOptions"/> when the sender is first built. Messages name the option, never its value.</summary>
internal sealed partial class OnboardingSignalOptionsValidator : IValidateOptions<OnboardingSignalOptions>
{
    [GeneratedRegex(@"^[A-Za-z0-9](?:[A-Za-z0-9._-]{0,258}[A-Za-z0-9])?\z", RegexOptions.CultureInvariant)]
    private static partial Regex QueueNamePattern();

    [GeneratedRegex(@"^[A-Za-z0-9](?:[A-Za-z0-9-]*[A-Za-z0-9])?(?:\.[A-Za-z0-9](?:[A-Za-z0-9-]*[A-Za-z0-9])?)+\z", RegexOptions.CultureInvariant)]
    private static partial Regex NamespacePattern();

    public ValidateOptionsResult Validate(string? name, OnboardingSignalOptions options)
    {
        var failures = new List<string>();
        if (string.IsNullOrWhiteSpace(options.FullyQualifiedNamespace) || !NamespacePattern().IsMatch(options.FullyQualifiedNamespace))
        {
            failures.Add($"{OnboardingSignalOptions.SectionName}:FullyQualifiedNamespace is required and must be a Service Bus namespace host name (no connection string, no key).");
        }

        if (string.IsNullOrWhiteSpace(options.QueueName) || !QueueNamePattern().IsMatch(options.QueueName))
        {
            failures.Add($"{OnboardingSignalOptions.SectionName}:QueueName must be a valid Service Bus queue name.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}

/// <summary>
/// Registers the job's batch signal sender (ADR-010: a concrete sender, one feature-module extension, called once from
/// <see cref="OnboardingJobModule.AddOnboardingJob"/>).
/// </summary>
/// <remarks>
/// <para><b>Lazy.</b> Nothing here connects or validates at start: the options are checked, and the Service Bus client and sender built, when
/// a stage first resolves <see cref="ServiceBusImportBatchSignalSender"/>. A stage that sends no signal, and <c>noop</c>, need no Service Bus
/// settings. This is the composition root where the job builds its one <see cref="ServiceBusClient"/> (the job's own managed identity,
/// never a key; the ServiceBusClientGuardTests list names this file).</para>
/// </remarks>
public static class SignalServiceCollectionExtensions
{
    /// <summary>Registers the signal options, the Service Bus client and sender, and the sender; and the batch store it reads through, unless already registered.</summary>
    public static IServiceCollection AddOnboardingSignals(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddSingleton<IValidateOptions<OnboardingSignalOptions>, OnboardingSignalOptionsValidator>();
        services.AddOptions<OnboardingSignalOptions>().Bind(configuration.GetSection(OnboardingSignalOptions.SectionName)); // no ValidateOnStart: see the remarks

        // The batch store the sender reads the status through (the same one the stage runs use; whichever task registers it first wins).
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IGenericEntityService>(sp => sp.GetRequiredService<DataverseServiceClientImpl>());
        services.TryAddTransient<ImportBatchStore>();

        services.AddSingleton(sp =>
        {
            var options = sp.GetRequiredService<IOptions<OnboardingSignalOptions>>().Value; // throws OptionsValidationException, naming the option
            return new ServiceBusClient(options.FullyQualifiedNamespace, sp.GetRequiredService<TokenCredential>());
        });
        services.AddSingleton(sp =>
        {
            var options = sp.GetRequiredService<IOptions<OnboardingSignalOptions>>().Value;
            return new ServiceBusImportBatchSignalSender(
                sp.GetRequiredService<ImportBatchStore>(),
                sp.GetRequiredService<ServiceBusClient>().CreateSender(options.QueueName),
                sp.GetRequiredService<TimeProvider>(),
                sp.GetRequiredService<ILogger<ServiceBusImportBatchSignalSender>>());
        });
        return services;
    }
}
