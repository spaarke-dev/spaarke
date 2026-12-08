using System.ComponentModel.DataAnnotations;

namespace Sprk.Bff.Api.Configuration;

/// <summary>
/// <c>Telemetry:Sampling</c> — which trace sampler the BFF exports with (#2158, #3801).
/// </summary>
/// <remarks>
/// <para>
/// The Azure Monitor distro's default sampler keeps at most 5 root traces a second across the whole process.
/// The scheduled jobs' Dataverse SDK calls and their <c>DefaultAzureCredential.GetToken</c> spans run with no
/// parent Activity, so each one is its own root trace (about 19 a second on dev). They spent that budget and user
/// requests were kept about 1 time in 7 to 10, with their dependencies and logs (#2158). <see cref="TraceSamplingMode.RequestFirst"/>
/// keeps every request trace and a small share of the parentless background spans instead.
/// </para>
/// <para>
/// Bound and validated at startup by <c>TelemetryModule</c> (<c>ValidateDataAnnotations</c> + <c>ValidateOnStart</c>):
/// a ratio outside 0–1 or an unknown mode stops the app. App Service form: <c>Telemetry__Sampling__Mode</c>,
/// <c>Telemetry__Sampling__RequestRatio</c>, <c>Telemetry__Sampling__BackgroundRatio</c>.
/// </para>
/// </remarks>
public sealed class TraceSamplingOptions
{
    public const string SectionName = "Telemetry:Sampling";

    /// <summary>
    /// <see cref="TraceSamplingMode.RequestFirst"/> (default) replaces the distro's sampler with
    /// <c>Telemetry.RequestFirstSampler</c>. <see cref="TraceSamplingMode.Distro"/> leaves the distro's own sampler
    /// in place, including any <c>OTEL_TRACES_SAMPLER</c> / <c>OTEL_TRACES_SAMPLER_ARG</c> app settings.
    /// </summary>
    [EnumDataType(typeof(TraceSamplingMode))]
    public TraceSamplingMode Mode { get; set; } = TraceSamplingMode.RequestFirst;

    /// <summary>
    /// Share (0–1) of root units of work kept: <c>Server</c> spans (incoming HTTP requests), <c>Consumer</c> spans
    /// (Service Bus job handlers) and spans from our own <c>Sprk.*</c> / <c>Spaarke.*</c> ActivitySources. Default 1.0.
    /// </summary>
    [Range(0.0, 1.0)]
    public double RequestRatio { get; set; } = 1.0;

    /// <summary>
    /// Share (0–1) of every other root span kept — parentless library dependency spans of any kind (HttpClient /
    /// Dataverse SDK, Redis, Azure SDK spans such as <c>DefaultAzureCredential.GetToken</c>). Default 0.01.
    /// </summary>
    [Range(0.0, 1.0)]
    public double BackgroundRatio { get; set; } = 0.01;
}

/// <summary>The trace sampler the BFF uses; see <see cref="TraceSamplingOptions.Mode"/>.</summary>
public enum TraceSamplingMode
{
    /// <summary>Request traces at <c>RequestRatio</c>, parentless background spans at <c>BackgroundRatio</c>.</summary>
    RequestFirst = 0,

    /// <summary>The Azure Monitor distro's own sampler, untouched (the behaviour before #2158).</summary>
    Distro = 1,
}
