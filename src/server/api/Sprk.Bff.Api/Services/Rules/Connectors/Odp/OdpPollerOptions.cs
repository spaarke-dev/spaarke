using Microsoft.Extensions.Options;

namespace Sprk.Bff.Api.Services.Rules.Connectors.Odp;

/// <summary>
/// spaarke-rules-engine-r1 task 502 (FR-30), section <c>Rules:Connectors:Odp</c>. Ships off (ADR-018). The defaults are cautious: the office's
/// terms and quota for a product are unconfirmed (U-12), so every limit is an option and none states a quota. When <see cref="Enabled"/>,
/// the settings are checked at startup (<see cref="OdpPollerOptionsValidator"/>, ADR-018).
/// </summary>
internal sealed class OdpPollerOptions
{
    public const string SectionName = "Rules:Connectors:Odp";

    /// <summary>The deployment flag. False (the default): a run returns at once; nothing is read, no key is fetched, no request is sent.</summary>
    public bool Enabled { get; set; }

    /// <summary>The NAME of the Key Vault secret holding this environment's ODP key. No default; never the key itself.</summary>
    public string? ApiKeySecretName { get; set; }

    /// <summary>Requests per run; the remaining rights are polled by the next run.</summary>
    public int MaxRequestsPerRun { get; set; } = 200;

    /// <summary>The least time between the start of two requests.</summary>
    public int MinRequestIntervalMilliseconds { get; set; } = 1000;

    /// <summary>The wait after a 429 that names none. Never below <see cref="LeastRetryDelaySeconds"/>.</summary>
    public int MinRetryDelaySeconds { get; set; } = 5;

    /// <summary>The longest 429 wait spent inside a run; a longer one ends the run.</summary>
    public int MaxInlineRetryWaitSeconds { get; set; } = 60;

    /// <summary>How far back the first poll of a right reads. Six months covers the longest period a US office action leaves open.</summary>
    public int InitialLookbackDays { get; set; } = 183;

    /// <summary>Rights in a row that cannot be read, mapped or stored that end a run.</summary>
    public int MaxConsecutiveFailures { get; set; } = 3;

    /// <summary>No further right is started after this; the next run goes on. Well under the scheduler's two-hour run limit.</summary>
    public int MaxRunMinutes { get; set; } = 30;

    /// <summary>The least wait after a 429, whatever is configured.</summary>
    internal const int LeastRetryDelaySeconds = 5;

    internal TimeSpan MinRequestInterval => TimeSpan.FromMilliseconds(MinRequestIntervalMilliseconds);

    internal ConnectorLimits Limits => new(
        MaxRequestsPerRun,
        TimeSpan.FromSeconds(Math.Max(MinRetryDelaySeconds, LeastRetryDelaySeconds)),
        TimeSpan.FromSeconds(MaxInlineRetryWaitSeconds),
        InitialLookbackDays,
        MaxConsecutiveFailures,
        TimeSpan.FromMinutes(MaxRunMinutes));
}

/// <summary>The startup check of <see cref="OdpPollerOptions"/> (ADR-018). A connector that is off is not checked.</summary>
internal sealed class OdpPollerOptionsValidator : IValidateOptions<OdpPollerOptions>
{
    public ValidateOptionsResult Validate(string? name, OdpPollerOptions options)
    {
        if (!options.Enabled)
            return ValidateOptionsResult.Success;

        var failures = new List<string>();
        if (string.IsNullOrWhiteSpace(options.ApiKeySecretName))
            failures.Add($"{OdpPollerOptions.SectionName}:{nameof(options.ApiKeySecretName)} is required when Enabled is true.");

        Within(nameof(options.MaxRequestsPerRun), options.MaxRequestsPerRun, 1, 5000);
        Within(nameof(options.MinRequestIntervalMilliseconds), options.MinRequestIntervalMilliseconds, 200, 60_000);
        Within(nameof(options.MinRetryDelaySeconds), options.MinRetryDelaySeconds, OdpPollerOptions.LeastRetryDelaySeconds, 3600);
        Within(nameof(options.MaxInlineRetryWaitSeconds), options.MaxInlineRetryWaitSeconds, 0, 600);
        Within(nameof(options.InitialLookbackDays), options.InitialLookbackDays, 1, 3650);
        Within(nameof(options.MaxConsecutiveFailures), options.MaxConsecutiveFailures, 1, 100);
        Within(nameof(options.MaxRunMinutes), options.MaxRunMinutes, 1, 60);

        return failures.Count > 0 ? ValidateOptionsResult.Fail(failures) : ValidateOptionsResult.Success;

        void Within(string setting, int value, int least, int most)
        {
            if (value < least || value > most)
                failures.Add($"{OdpPollerOptions.SectionName}:{setting} must be from {least} to {most}.");
        }
    }
}
