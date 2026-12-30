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

    /// <summary>The most mapped rows of a batch that are validated (<c>Validation:MaxRowsPerBatch</c>).</summary>
    public long MaxRowsPerBatch { get; set; } = 10_000_000;

    /// <summary>Upper bounds for <see cref="DataverseChunkSize"/> and <see cref="DataverseParallelism"/>.</summary>
    public const int MaxDataverseChunkSize = 2_000;
    public const int MaxDataverseParallelism = 52;

    /// <summary>The most keys one query to Dataverse asks for (<c>Validation:DataverseChunkSize</c>).</summary>
    public int DataverseChunkSize { get; set; } = 500;

    /// <summary>The most queries to Dataverse at one time (<c>Validation:DataverseParallelism</c>).</summary>
    public int DataverseParallelism { get; set; } = 4;

    /// <summary>Upper bound for <see cref="MaxAnswerCalls"/>.</summary>
    public const int MaxMaxAnswerCalls = 10_000;

    /// <summary>The most calls that one validation makes to an answer route of the BFF (<c>Validation:MaxAnswerCalls</c>); the checks
    /// that ask about owners share them.</summary>
    public int MaxAnswerCalls { get; set; } = 200;
}

/// <summary>Validates <see cref="ValidationOptions"/> at start. A failure names the option, never its value.</summary>
public sealed class ValidationOptionsValidator : IValidateOptions<ValidationOptions>
{
    public ValidateOptionsResult Validate(string? name, ValidationOptions options) =>
        options.MaxReportBytes is not (>= 1 and <= ValidationOptions.MaxMaxReportBytes)
            ? ValidateOptionsResult.Fail($"{ValidationOptions.SectionName}:MaxReportBytes must be between 1 and {ValidationOptions.MaxMaxReportBytes}.")
            : options.MaxRowsPerBatch < 1 ? ValidateOptionsResult.Fail($"{ValidationOptions.SectionName}:MaxRowsPerBatch must be at least 1.")
            : options.DataverseChunkSize is not (>= 1 and <= ValidationOptions.MaxDataverseChunkSize)
            ? ValidateOptionsResult.Fail($"{ValidationOptions.SectionName}:DataverseChunkSize must be between 1 and {ValidationOptions.MaxDataverseChunkSize}.")
            : options.DataverseParallelism is not (>= 1 and <= ValidationOptions.MaxDataverseParallelism)
            ? ValidateOptionsResult.Fail($"{ValidationOptions.SectionName}:DataverseParallelism must be between 1 and {ValidationOptions.MaxDataverseParallelism}.")
            : options.MaxAnswerCalls is not (>= 1 and <= ValidationOptions.MaxMaxAnswerCalls)
            ? ValidateOptionsResult.Fail($"{ValidationOptions.SectionName}:MaxAnswerCalls must be between 1 and {ValidationOptions.MaxMaxAnswerCalls}.")
            : ValidateOptionsResult.Success;
}
