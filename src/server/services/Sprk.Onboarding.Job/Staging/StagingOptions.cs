using Microsoft.Extensions.Options;
using Sprk.Onboarding.Job.Stages;

namespace Sprk.Onboarding.Job.Staging;

/// <summary>The staging stores the job knows about (<c>Staging:Kind</c>).</summary>
public static class StagingKinds
{
    public const string Blob = "Blob";
    public const string Sql = "Sql";
}

/// <summary>
/// Staging configuration. Holds identifiers only: no key, SAS or connection string exists here (ADR-028). The job reads
/// <c>Staging:Kind</c>, <c>Staging:BlobEndpoint</c> and <c>Staging:Container</c>; on a stamp the Container Apps Job (task 018) sets
/// <c>Onboarding__StagingBlobEndpoint</c> and <c>Onboarding__StagingContainer</c>, which <see cref="StagingModule"/> uses when the
/// <c>Staging:</c> values are not set.
/// </summary>
public sealed class StagingOptions
{
    public const string SectionName = "Staging";

    /// <summary>The store implementation: <see cref="StagingKinds.Blob"/> (the default) or, from task 020, <see cref="StagingKinds.Sql"/>.</summary>
    public string Kind { get; set; } = StagingKinds.Blob;

    /// <summary>The stamp storage account's blob endpoint, for example <c>https://{account}.blob.core.windows.net</c>.</summary>
    public string? BlobEndpoint { get; set; }

    /// <summary>The staging container (<c>onboarding-staging</c>, created by task 018).</summary>
    public string? Container { get; set; }

    /// <summary>True when <see cref="Kind"/> names the Blob store.</summary>
    public bool IsBlob => string.Equals(Kind, StagingKinds.Blob, StringComparison.OrdinalIgnoreCase);

    /// <summary>True when <see cref="Kind"/> names the SQL store.</summary>
    public bool IsSql => string.Equals(Kind, StagingKinds.Sql, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Validates <see cref="StagingOptions"/> at start (<c>ValidateOnStart</c>). The kind is always checked. The Blob endpoint and
/// container are required for every stage except <c>noop</c>, which touches no store and so runs on a developer machine and in
/// the image's CI check. Failure messages name the option, never its value.
/// </summary>
public sealed class StagingOptionsValidator : IValidateOptions<StagingOptions>
{
    private static readonly string[] SecretMarkers = ["accountkey=", "sharedaccesssignature=", "defaultendpointsprotocol=", "sig=", "sv="];

    private readonly JobInvocation? _invocation;

    public StagingOptionsValidator(JobInvocation? invocation = null) => _invocation = invocation;

    public ValidateOptionsResult Validate(string? name, StagingOptions options)
    {
        var failures = new List<string>();

        if (options.IsSql)
        {
            failures.Add($"{StagingOptions.SectionName}:Kind '{StagingKinds.Sql}' is not available yet (the SQL staging store is task 020). Use '{StagingKinds.Blob}'.");
        }
        else if (!options.IsBlob)
        {
            failures.Add($"{StagingOptions.SectionName}:Kind must be '{StagingKinds.Blob}' or '{StagingKinds.Sql}'.");
        }

        var needsStore = !string.Equals(_invocation?.Stage, StageNames.Noop, StringComparison.OrdinalIgnoreCase);
        if (options.IsBlob && needsStore)
        {
            if (string.IsNullOrWhiteSpace(options.BlobEndpoint))
            {
                failures.Add($"{StagingOptions.SectionName}:BlobEndpoint (or Onboarding:StagingBlobEndpoint) is required.");
            }
            else if (CarriesSecret(options.BlobEndpoint))
            {
                failures.Add($"{StagingOptions.SectionName}:BlobEndpoint must be a bare blob endpoint URI. Connection strings, account keys and SAS tokens are not accepted: the store authenticates with managed identity only (ADR-028).");
            }
            else if (!Uri.TryCreate(options.BlobEndpoint.Trim(), UriKind.Absolute, out var endpoint)
                     || endpoint.Scheme != Uri.UriSchemeHttps
                     || !string.IsNullOrEmpty(endpoint.Query))
            {
                failures.Add($"{StagingOptions.SectionName}:BlobEndpoint must be an absolute https URI with no query string.");
            }

            if (string.IsNullOrWhiteSpace(options.Container))
            {
                failures.Add($"{StagingOptions.SectionName}:Container (or Onboarding:StagingContainer) is required.");
            }
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    private static bool CarriesSecret(string endpoint) =>
        SecretMarkers.Any(marker => endpoint.Contains(marker, StringComparison.OrdinalIgnoreCase));
}
