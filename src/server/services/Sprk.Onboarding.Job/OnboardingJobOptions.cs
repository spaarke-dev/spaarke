using Microsoft.Extensions.Options;
using Sprk.Onboarding.Job.Stages;

namespace Sprk.Onboarding.Job;

/// <summary>
/// Job configuration. Holds identifiers and limits only; there is no secret, key, connection string
/// or SAS here (ADR-028). The values come from the Container Apps Job's environment (task 018):
/// <c>Dataverse__ServiceUrl</c> and <c>AZURE_CLIENT_ID</c> (the job's user-assigned managed identity).
/// </summary>
public sealed class OnboardingJobOptions
{
    /// <summary>Configuration section for the optional overrides below.</summary>
    public const string SectionName = "Onboarding";

    /// <summary>Default and bound for <see cref="StageTimeoutMinutes"/>.</summary>
    public const int DefaultStageTimeoutMinutes = 360;
    public const int MaxStageTimeoutMinutes = 1440;

    /// <summary>The stamp's Dataverse environment URL (configuration key <c>Dataverse:ServiceUrl</c>).</summary>
    public string? DataverseServiceUrl { get; set; }

    /// <summary>The job's user-assigned managed identity client id (<c>AZURE_CLIENT_ID</c>).</summary>
    public string? ManagedIdentityClientId { get; set; }

    /// <summary>Hard cap on one stage's run time, in minutes (<c>Onboarding:StageTimeoutMinutes</c>).</summary>
    public int StageTimeoutMinutes { get; set; } = DefaultStageTimeoutMinutes;
}

/// <summary>
/// Validates <see cref="OnboardingJobOptions"/> at start (<c>ValidateOnStart</c>), before any stage runs.
/// The stamp identity values are required for every stage except <c>noop</c>, which touches neither
/// Azure nor Dataverse and so also runs on a developer machine and in the image's CI check.
/// Failure messages name the option, never its value.
/// </summary>
public sealed class OnboardingJobOptionsValidator : IValidateOptions<OnboardingJobOptions>
{
    private readonly JobInvocation? _invocation;

    public OnboardingJobOptionsValidator(JobInvocation? invocation = null) => _invocation = invocation;

    public ValidateOptionsResult Validate(string? name, OnboardingJobOptions options)
    {
        var failures = new List<string>();

        if (options.StageTimeoutMinutes is < 1 or > OnboardingJobOptions.MaxStageTimeoutMinutes)
        {
            failures.Add(
                $"{OnboardingJobOptions.SectionName}:StageTimeoutMinutes must be between 1 and " +
                $"{OnboardingJobOptions.MaxStageTimeoutMinutes}.");
        }

        var needsStampConfiguration = !string.Equals(_invocation?.Stage, StageNames.Noop, StringComparison.OrdinalIgnoreCase);
        if (needsStampConfiguration)
        {
            if (!Uri.TryCreate(options.DataverseServiceUrl, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps)
            {
                failures.Add("Dataverse:ServiceUrl is required and must be an absolute https URL.");
            }

            if (!Guid.TryParse(options.ManagedIdentityClientId, out var clientId) || clientId == Guid.Empty)
            {
                failures.Add("AZURE_CLIENT_ID (the job's user-assigned managed identity client id) is required and must be a GUID.");
            }
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
