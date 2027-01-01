using Microsoft.Extensions.Options;

namespace Sprk.Bff.Api.Services.Monitoring;

/// <summary>
/// The "Monitoring administrators" team (spaarke-data-onboarding-r1 task 043), section <c>MonitoringAdmin</c>. The team is configured by its
/// id. A name and a business unit may stand beside the id and then narrow it, never instead of it: a team can be renamed. Unset is a runtime
/// state: <see cref="MonitoringAdministrators"/> refuses everyone. A malformed value, or a name or unit without the id, fails at start.
/// </summary>
public sealed class MonitoringAdminOptions
{
    /// <summary>The configuration section.</summary>
    public const string SectionName = "MonitoringAdmin";

    internal const string TeamIdKey = SectionName + ":" + nameof(TeamId);
    internal const string TeamNameKey = SectionName + ":" + nameof(TeamName);
    internal const string BusinessUnitIdKey = SectionName + ":" + nameof(BusinessUnitId);

    /// <summary>The team's id.</summary>
    public string? TeamId { get; set; }

    /// <summary>Optional, beside <see cref="TeamId"/>: the name the team must have.</summary>
    public string? TeamName { get; set; }

    /// <summary>Optional, beside <see cref="TeamId"/>: the business unit the team must be in.</summary>
    public string? BusinessUnitId { get; set; }
}

/// <summary>Start-up validation of <see cref="MonitoringAdminOptions"/>: a malformed value fails, an unset one does not.</summary>
public sealed class MonitoringAdminOptionsValidator : IValidateOptions<MonitoringAdminOptions>
{
    /// <inheritdoc />
    public ValidateOptionsResult Validate(string? name, MonitoringAdminOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var failures = new List<string>();

        static bool IsGuidOrEmpty(string? value) =>
            string.IsNullOrWhiteSpace(value) || (Guid.TryParse(value.Trim(), out var id) && id != Guid.Empty);

        if (!IsGuidOrEmpty(options.TeamId))
            failures.Add($"{MonitoringAdminOptions.TeamIdKey} must be a non-empty GUID when set.");
        if (!IsGuidOrEmpty(options.BusinessUnitId))
            failures.Add($"{MonitoringAdminOptions.BusinessUnitIdKey} must be a non-empty GUID when set.");
        if (string.IsNullOrWhiteSpace(options.TeamId)
            && (!string.IsNullOrWhiteSpace(options.TeamName) || !string.IsNullOrWhiteSpace(options.BusinessUnitId)))
        {
            failures.Add($"{MonitoringAdminOptions.TeamIdKey} is required when the team is configured; a name and business unit alone are not accepted (a team can be renamed).");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
