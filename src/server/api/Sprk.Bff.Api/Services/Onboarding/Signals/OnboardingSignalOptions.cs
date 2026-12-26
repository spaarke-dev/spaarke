using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using Spaarke.Contracts.Onboarding;

namespace Sprk.Bff.Api.Services.Onboarding.Signals;

/// <summary>
/// Settings of the batch signal publisher (spaarke-data-onboarding-r1 task 063), section <c>OnboardingSignals</c>. The only setting is
/// the queue name; the Service Bus namespace and the managed identity are the BFF's own (<c>ServiceBus:FullyQualifiedNamespace</c>,
/// ADR-028), and the identity's Data Sender role on this queue is granted in <c>onboarding-job.bicep</c> when the stamp deploys the job.
/// </summary>
public sealed class OnboardingSignalOptions
{
    /// <summary>The configuration section.</summary>
    public const string SectionName = "OnboardingSignals";

    /// <summary>The queue the signals go to; the contract's name by default (the queue exists only on stamps that deploy the onboarding job).</summary>
    public string QueueName { get; set; } = ImportBatchSignalContract.QueueName;
}

/// <summary>Start-up validation of <see cref="OnboardingSignalOptions"/>: a queue name Service Bus accepts. Failure messages name the option, never a value.</summary>
public sealed partial class OnboardingSignalOptionsValidator : IValidateOptions<OnboardingSignalOptions>
{
    [GeneratedRegex(@"^[A-Za-z0-9](?:[A-Za-z0-9._-]{0,258}[A-Za-z0-9])?\z", RegexOptions.CultureInvariant)]
    private static partial Regex QueueNamePattern();

    public ValidateOptionsResult Validate(string? name, OnboardingSignalOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.QueueName) || !QueueNamePattern().IsMatch(options.QueueName))
        {
            return ValidateOptionsResult.Fail($"{OnboardingSignalOptions.SectionName}:QueueName must be a valid Service Bus queue name.");
        }

        return ValidateOptionsResult.Success;
    }
}
