using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using Sprk.Bff.Api.Infrastructure.Storage;
using Sprk.Bff.Api.Services.Dataverse;

namespace Sprk.Bff.Api.Services.Onboarding;

/// <summary>
/// The onboarding admin settings (spaarke-data-onboarding-r1 task 036c), section <c>OnboardingAdmin</c>: the batch approver team, the
/// onboarding staging container the approval reads the validation report from, the report size cap and the four-eyes switch.
/// </summary>
/// <remarks>
/// <para><b>Team.</b> The approver team is configured by id (<see cref="BatchApproverTeamId"/>, preferred), or by name and business unit.
/// The keys are the ones task 036a's ownership resolver reads (<see cref="ConfiguredOwnerTeamReference.ImportBatchApprover"/>), so the team
/// whose members may approve is the team that owns every row filed under a batch. Unset is a runtime state, not a start failure: every
/// approval is then refused (403, fail closed). A malformed value fails at start.</para>
/// <para><b>Staging.</b> <see cref="StagingBlobEndpoint"/> is the onboarding staging account (managed identity, never a key or SAS);
/// unset means "not configured" (the approval answers 503). The BFF reads ONE blob per batch from it, the validation report, by a path it
/// builds from the batch id (<see cref="OnboardingStagedReportReader.PathOf"/>); it never lists the container or reads staged rows.</para>
/// <para><b>Four-eyes</b> (D-ON-18, uac-r2 2026-12-08): <see cref="RequireFourEyes"/> defaults to TRUE. Turning it off is an owner decision
/// recorded in the deployment guide; while off, the stager may approve and the Decision Record says four-eyes was off.</para>
/// </remarks>
public sealed class OnboardingAdminOptions
{
    /// <summary>The configuration section.</summary>
    public const string SectionName = "OnboardingAdmin";

    /// <summary>The default staging container (task 018's <c>onboarding-staging</c>).</summary>
    public const string DefaultStagingContainer = "onboarding-staging";

    /// <summary>The default cap on the staged validation report's size: 4 MiB.</summary>
    public const int DefaultMaxReportBytes = 4 * 1024 * 1024;

    /// <summary>The largest cap that can be configured: 32 MiB (the stored-file limit is far above; the report is a summary).</summary>
    public const int MaxMaxReportBytes = 32 * 1024 * 1024;

    /// <summary><c>OnboardingAdmin:BatchApproverTeamId</c> (<see cref="ConfiguredOwnerTeamReference.ImportBatchApproverTeamIdKey"/>).</summary>
    public string? BatchApproverTeamId { get; set; }

    /// <summary><c>OnboardingAdmin:BatchApproverTeamName</c>, used with <see cref="BatchApproverBusinessUnitId"/> when no id is set.</summary>
    public string? BatchApproverTeamName { get; set; }

    /// <summary><c>OnboardingAdmin:BatchApproverBusinessUnitId</c>.</summary>
    public string? BatchApproverBusinessUnitId { get; set; }

    /// <summary>The onboarding staging account's blob endpoint (<c>https://{account}.blob.core.windows.net</c>); empty: not configured.</summary>
    public string? StagingBlobEndpoint { get; set; }

    /// <summary>The staging container.</summary>
    public string StagingContainer { get; set; } = DefaultStagingContainer;

    /// <summary>The largest validation report the approval reads (checked BEFORE the read).</summary>
    public int MaxReportBytes { get; set; } = DefaultMaxReportBytes;

    /// <summary>Four-eyes: the approver may not be anyone who staged or validated the batch. Default TRUE.</summary>
    public bool RequireFourEyes { get; set; } = true;

    /// <summary>True when a staging endpoint is set.</summary>
    public bool IsStagingConfigured => !string.IsNullOrWhiteSpace(StagingBlobEndpoint);
}

/// <summary>Start-up validation of <see cref="OnboardingAdminOptions"/>: a malformed value fails; an unset one is a runtime state.</summary>
public sealed partial class OnboardingAdminOptionsValidator : IValidateOptions<OnboardingAdminOptions>
{
    [GeneratedRegex("^[a-z0-9](?:[a-z0-9]|-(?=[a-z0-9])){2,62}$", RegexOptions.CultureInvariant)]
    private static partial Regex ContainerName();

    /// <inheritdoc />
    public ValidateOptionsResult Validate(string? name, OnboardingAdminOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var failures = new List<string>();

        static bool IsGuidOrEmpty(string? value) =>
            string.IsNullOrWhiteSpace(value) || (Guid.TryParse(value.Trim(), out var id) && id != Guid.Empty);

        if (!IsGuidOrEmpty(options.BatchApproverTeamId))
            failures.Add($"{OnboardingAdminOptions.SectionName}:BatchApproverTeamId must be a non-empty GUID when set.");
        if (!IsGuidOrEmpty(options.BatchApproverBusinessUnitId))
            failures.Add($"{OnboardingAdminOptions.SectionName}:BatchApproverBusinessUnitId must be a non-empty GUID when set.");
        if (string.IsNullOrWhiteSpace(options.BatchApproverTeamId)
            && string.IsNullOrWhiteSpace(options.BatchApproverTeamName) != string.IsNullOrWhiteSpace(options.BatchApproverBusinessUnitId))
        {
            failures.Add($"{OnboardingAdminOptions.SectionName}: set BatchApproverTeamId, or BatchApproverTeamName together with BatchApproverBusinessUnitId.");
        }

        if (options.IsStagingConfigured)
        {
            try
            {
                _ = BlobEndpointRules.ParseManagedIdentityEndpoint(options.StagingBlobEndpoint!, $"{OnboardingAdminOptions.SectionName}:StagingBlobEndpoint");
            }
            catch (InvalidOperationException ex)
            {
                failures.Add(ex.Message);
            }
        }

        if (string.IsNullOrWhiteSpace(options.StagingContainer) || !ContainerName().IsMatch(options.StagingContainer))
            failures.Add($"{OnboardingAdminOptions.SectionName}:StagingContainer must be a valid blob container name.");
        if (options.MaxReportBytes is < 1 or > OnboardingAdminOptions.MaxMaxReportBytes)
            failures.Add($"{OnboardingAdminOptions.SectionName}:MaxReportBytes must be from 1 to {OnboardingAdminOptions.MaxMaxReportBytes}.");

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
