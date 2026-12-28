using Microsoft.Extensions.Options;

namespace Sprk.Onboarding.Job.Stages.Validate;

/// <summary>The limits of the validation stage. It holds no address and no secret.</summary>
public sealed class ValidationOptions
{
    /// <summary>The configuration section.</summary>
    public const string SectionName = "Validation";

    /// <summary>Default and bound for <see cref="MaxReportBytes"/>: those of the reader in the BFF.</summary>
    public const int DefaultMaxReportBytes = 4 * 1024 * 1024;
    public const int MaxMaxReportBytes = 32 * 1024 * 1024;

    /// <summary>The largest validation report that is stored, in bytes (<c>Validation:MaxReportBytes</c>). It is not to be more than the
    /// BFF's own setting reads.</summary>
    public int MaxReportBytes { get; set; } = DefaultMaxReportBytes;
}

/// <summary>Validates <see cref="ValidationOptions"/> at start. A failure names the option, never its value.</summary>
public sealed class ValidationOptionsValidator : IValidateOptions<ValidationOptions>
{
    public ValidateOptionsResult Validate(string? name, ValidationOptions options) =>
        options.MaxReportBytes is >= 1 and <= ValidationOptions.MaxMaxReportBytes
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail($"{ValidationOptions.SectionName}:MaxReportBytes must be between 1 and {ValidationOptions.MaxMaxReportBytes}.");
}
