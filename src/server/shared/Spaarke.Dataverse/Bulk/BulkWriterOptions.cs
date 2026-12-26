using Microsoft.Extensions.Options;

namespace Spaarke.Dataverse.Bulk;

/// <summary>
/// The bulk writer's tuning (FR-14, design §7.2). Bound from <see cref="SectionName"/> and validated at start
/// (<see cref="BulkWriterOptionsValidator"/>, ADR-010).
/// </summary>
public sealed class BulkWriterOptions
{
    /// <summary>The configuration section.</summary>
    public const string SectionName = "Dataverse:BulkWriter";

    /// <summary>Smallest allowed <see cref="ChunkSize"/>.</summary>
    public const int MinChunkSize = 100;

    /// <summary>Largest allowed <see cref="ChunkSize"/> (also <c>ExecuteMultiple</c>'s limit, so a chunk always fits the
    /// continue-on-error fallback).</summary>
    public const int MaxChunkSize = 1000;

    /// <summary>Rows per bulk request: 100 to 1,000, default 500 (research §1).</summary>
    public int ChunkSize { get; set; } = 500;

    /// <summary>
    /// An optional cap below the server's hint. The writer never runs more requests at once than
    /// <c>RecommendedDegreesOfParallelism</c>; this can only lower that. Null: the hint alone.
    /// </summary>
    public int? MaxDegreeOfParallelism { get; set; }

    /// <summary>How often the writer re-reads the server's DOP hint (default 5 minutes).</summary>
    public TimeSpan DopRefreshInterval { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// A failed request is halved and retried while it holds more rows than this; a request this small or smaller that still
    /// fails goes through <c>ExecuteMultiple</c> continue-on-error so each bad row is named (default 25).
    /// </summary>
    public int MinSplitSize { get; set; } = 25;

    /// <summary>
    /// How many times one request is resent after a service-protection refusal, each after its <c>Retry-After</c> (default 10).
    /// Past that the rows are reported Failed, unconfirmed, and their chunk is resent on the next run.
    /// </summary>
    public int MaxThrottleRetries { get; set; } = 10;

    internal BulkWriterOptions Copy() => (BulkWriterOptions)MemberwiseClone();
}

/// <summary>Validates <see cref="BulkWriterOptions"/> (ranges only).</summary>
public sealed class BulkWriterOptionsValidator : IValidateOptions<BulkWriterOptions>
{
    /// <inheritdoc />
    public ValidateOptionsResult Validate(string? name, BulkWriterOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var failures = new List<string>();

        if (options.ChunkSize is < BulkWriterOptions.MinChunkSize or > BulkWriterOptions.MaxChunkSize)
        {
            failures.Add($"{nameof(BulkWriterOptions.ChunkSize)} must be between {BulkWriterOptions.MinChunkSize} and " +
                         $"{BulkWriterOptions.MaxChunkSize}; it is {options.ChunkSize}.");
        }

        if (options.MaxDegreeOfParallelism is < 1)
        {
            failures.Add($"{nameof(BulkWriterOptions.MaxDegreeOfParallelism)} must be at least 1 when set.");
        }

        if (options.DopRefreshInterval <= TimeSpan.Zero)
        {
            failures.Add($"{nameof(BulkWriterOptions.DopRefreshInterval)} must be positive.");
        }

        if (options.MinSplitSize < 1 || options.MinSplitSize > options.ChunkSize)
        {
            failures.Add($"{nameof(BulkWriterOptions.MinSplitSize)} must be between 1 and {nameof(BulkWriterOptions.ChunkSize)}.");
        }

        if (options.MaxThrottleRetries is < 0 or > 100)
        {
            failures.Add($"{nameof(BulkWriterOptions.MaxThrottleRetries)} must be between 0 and 100.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    /// <summary>Throws <see cref="OptionsValidationException"/> when <paramref name="options"/> are invalid.</summary>
    internal static void ThrowIfInvalid(BulkWriterOptions options)
    {
        var result = new BulkWriterOptionsValidator().Validate(Options.DefaultName, options);
        if (result.Failed)
        {
            throw new OptionsValidationException(Options.DefaultName, typeof(BulkWriterOptions), result.Failures);
        }
    }
}
