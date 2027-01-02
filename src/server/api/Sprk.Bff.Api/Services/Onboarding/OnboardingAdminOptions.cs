using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using Sprk.Bff.Api.Infrastructure.Storage;
using Sprk.Bff.Api.Services.Dataverse;

namespace Sprk.Bff.Api.Services.Onboarding;

/// <summary>
/// The onboarding admin settings (spaarke-data-onboarding-r1 task 036c), section <c>OnboardingAdmin</c>: the batch approver team, the
/// onboarding staging container the approval reads the validation report from, the report size cap, the four-eyes switch and the job that runs
/// the stages.
/// </summary>
/// <remarks>
/// <para><b>Team.</b> The approver team is configured by its immutable id (<see cref="BatchApproverTeamId"/>, REQUIRED once any team key is
/// set; uac-r2 gate K-a, 2026-12-09). A name and business unit may be set beside it (they then narrow the id), never instead of it: a team
/// found by name would let an administrator who renames the team, and gives another team in that business unit its name, choose who may
/// approve. The keys are the ones task 036a's ownership resolver reads (<see cref="ConfiguredOwnerTeamReference.ImportBatchApprover"/>), so
/// the team whose members may approve is the team that owns every row filed under a batch. Unset is a runtime state, not a start failure:
/// every approval is then refused (403, fail closed). A malformed value, or a name or business unit without the id, fails at start.</para>
/// <para><b>Staging.</b> <see cref="StagingBlobEndpoint"/> is the onboarding staging account (managed identity, never a key or SAS);
/// unset means "not configured" (the approval answers 503). The BFF reads ONE blob per batch from it, the validation report, by a path it
/// builds from the batch id and the batch's report hash (<see cref="OnboardingStagedReportReader.PathOf"/>); it never lists the container or reads staged rows.</para>
/// <para><b>Four-eyes</b> (D-ON-18, uac-r2 2026-12-08): <see cref="RequireFourEyes"/> defaults to TRUE. Turning it off is an owner decision
/// recorded in the deployment guide; while off, the stager may approve and the Decision Record says four-eyes was off.</para>
/// <para><b>Job</b> (task 042): <see cref="JobResourceId"/> is the one Azure resource <see cref="OnboardingJobStarter"/> calls. Unset is a
/// runtime state: no stage can be started. Setting it in an environment is a live step on the owner's go.</para>
/// <para><b>Baseline</b> (task 045): <see cref="BaselineCap"/> has no default. Unset is a runtime state: no baseline pass runs.</para>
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

    /// <summary><c>OnboardingAdmin:BatchApproverTeamName</c>: optional, and only beside <see cref="BatchApproverTeamId"/> (it then narrows the id).</summary>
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

    /// <summary>The Azure resource id of the onboarding Container Apps job
    /// (<c>/subscriptions/{id}/resourceGroups/{name}/providers/Microsoft.App/jobs/{name}</c>); empty: this environment has none.</summary>
    public string? JobResourceId { get; set; }

    /// <summary>The <c>systemuserid</c> of the application user that the job works as; empty: no stage can be started, because nobody can say
    /// whether that user holds the rollback role (<see cref="Spaarke.Dataverse.Onboarding.RollbackRole"/>).</summary>
    public string? MigrationApplicationUserId { get; set; }

    /// <summary>The most Signals that one call of a batch's baseline pass writes; empty: no pass runs. It is chosen from a measurement.</summary>
    public int? BaselineCap { get; set; }

    /// <summary>True when the job is set.</summary>
    public bool IsJobConfigured => !string.IsNullOrWhiteSpace(JobResourceId);

    /// <summary>True when a staging endpoint is set.</summary>
    public bool IsStagingConfigured => !string.IsNullOrWhiteSpace(StagingBlobEndpoint);
}

/// <summary>
/// Start-up validation of <see cref="OnboardingAdminOptions"/>: a malformed value fails; an unset one is a runtime state. It also WARNS
/// (uac-r2 gate K-d, 2026-12-09), as <c>IdentityConfigurationValidator</c> does: with four-eyes off it logs one Warning at start naming
/// only the switch and the approver team id, so the owner decision is visible to an operator in every environment that runs with it.
/// </summary>
public sealed partial class OnboardingAdminOptionsValidator : IValidateOptions<OnboardingAdminOptions>
{
    [GeneratedRegex("^[a-z0-9](?:[a-z0-9]|-(?=[a-z0-9])){2,62}$", RegexOptions.CultureInvariant)]
    private static partial Regex ContainerName();

    /// <summary>A whole Container Apps job id and nothing after it: the managed identity's token goes to this address.</summary>
    [GeneratedRegex(
        @"^/subscriptions/[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}/resourceGroups/[\w().-]{0,89}[\w()-]/providers/Microsoft\.App/jobs/[a-z](?:[a-z0-9]|-(?=[a-z0-9])){1,31}\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex JobId();

    private readonly ILogger<OnboardingAdminOptionsValidator> _logger;

    /// <summary>Optional logger, so the validator stays directly constructible in tests; null logs nothing.</summary>
    public OnboardingAdminOptionsValidator(ILogger<OnboardingAdminOptionsValidator>? logger = null)
    {
        _logger = logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<OnboardingAdminOptionsValidator>.Instance;
    }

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
        if (!IsGuidOrEmpty(options.MigrationApplicationUserId))
            failures.Add($"{OnboardingAdminOptions.SectionName}:MigrationApplicationUserId must be a non-empty GUID when set.");
        if (string.IsNullOrWhiteSpace(options.BatchApproverTeamId)
            && (!string.IsNullOrWhiteSpace(options.BatchApproverTeamName) || !string.IsNullOrWhiteSpace(options.BatchApproverBusinessUnitId)))
        {
            // uac-r2 gate K-a: the approver team is bound by its immutable id. A name (and business unit) alone is refused: a renamed team,
            // and another team given its name, would change who may approve.
            failures.Add($"{OnboardingAdminOptions.SectionName}:BatchApproverTeamId is required when the approver team is configured; a team name and business unit alone are not accepted (a team can be renamed).");
        }

        if (!options.RequireFourEyes)
        {
            _logger.LogWarning(
                "{Section}:RequireFourEyes is {RequireFourEyes}: a person who staged or validated an import batch may approve it (approver team {BatchApproverTeamId}). This is an owner decision recorded in the deployment guide.",
                OnboardingAdminOptions.SectionName, options.RequireFourEyes,
                Guid.TryParse(options.BatchApproverTeamId?.Trim(), out var teamId) ? (Guid?)teamId : null);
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
        if (options.BaselineCap is < 1)
            failures.Add($"{OnboardingAdminOptions.SectionName}:BaselineCap must be greater than 0 when set.");
        if (options.IsJobConfigured && !JobId().IsMatch(options.JobResourceId!.Trim()))
            failures.Add($"{OnboardingAdminOptions.SectionName}:JobResourceId must be the resource id of a Container Apps job (Microsoft.App/jobs) when set.");

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
