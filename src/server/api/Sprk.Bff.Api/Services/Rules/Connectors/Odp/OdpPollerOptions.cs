namespace Sprk.Bff.Api.Services.Rules.Connectors.Odp;

/// <summary>
/// spaarke-rules-engine-r1 task 502 (FR-30), section <c>Rules:Connectors:Odp</c>. Ships off (ADR-018). The defaults are cautious: the office's
/// terms and quota for a product are unconfirmed (U-12), so every limit is an option and none states a quota.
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

    /// <summary>The wait after a 429 that names none. Never below 5.</summary>
    public int MinRetryDelaySeconds { get; set; } = 5;

    /// <summary>The longest 429 wait spent inside a run; a longer one ends the run.</summary>
    public int MaxInlineRetryWaitSeconds { get; set; } = 60;

    /// <summary>How far back the first poll of a right reads. Six months covers the longest period a US office action leaves open.</summary>
    public int InitialLookbackDays { get; set; } = 183;

    /// <summary>Failed requests in a row that end a run.</summary>
    public int MaxConsecutiveFailures { get; set; } = 3;

    internal TimeSpan MinRequestInterval => TimeSpan.FromMilliseconds(Math.Clamp(MinRequestIntervalMilliseconds, 200, 60_000));

    internal ConnectorLimits Limits => new(
        Math.Clamp(MaxRequestsPerRun, 1, 5000),
        TimeSpan.FromSeconds(Math.Clamp(MinRetryDelaySeconds, 5, 3600)),
        TimeSpan.FromSeconds(Math.Clamp(MaxInlineRetryWaitSeconds, 0, 600)),
        Math.Clamp(InitialLookbackDays, 1, 3650),
        Math.Clamp(MaxConsecutiveFailures, 1, 100));
}
