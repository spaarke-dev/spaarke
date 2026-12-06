using System.Diagnostics;
using OpenTelemetry.Trace;

namespace Sprk.Bff.Api.Telemetry;

/// <summary>
/// Trace sampler that keeps user requests first (#2158, #3801). Set by <c>TelemetryModule</c> when
/// <c>Telemetry:Sampling:Mode</c> is <c>RequestFirst</c>, replacing the Azure Monitor distro's rate-limited sampler.
/// </summary>
/// <remarks>
/// <para>Decisions, in order:</para>
/// <list type="number">
///   <item><b>Local parent</b> (a span started inside another span of this process): follow the parent. A sampled
///   parent keeps the child and the child carries the parent's <c>microsoft.sample_rate</c>; an unsampled parent
///   leaves the child unsampled.</item>
///   <item><b>Remote parent with the sampled flag</b> (<c>traceparent</c> ending <c>-01</c>): keep it, at rate 100.</item>
///   <item><b>Root</b>, or a remote parent without the sampled flag: a unit of work — a
///   <see cref="ActivityKind.Server"/> span (an incoming HTTP request), a <see cref="ActivityKind.Consumer"/> span
///   (a Service Bus message handled by an ADR-004 job handler), or a span from one of our own ActivitySources
///   (<c>Sprk.*</c> / <c>Spaarke.*</c>, e.g. a detached playbook run's node) — is kept at <c>requestRatio</c>. Any
///   other root — a parentless library dependency span of any kind: HttpClient / Dataverse SDK (Client), Redis, Azure
///   SDK spans such as <c>DefaultAzureCredential.GetToken</c> (Internal) — is kept at <c>backgroundRatio</c>. With
///   trace-based log sampling a root's ratio also decides its log lines, which is why units of work get
///   <c>requestRatio</c>. An unsampled upstream caller cannot make the BFF drop its own unit of work.</item>
/// </list>
/// <para>
/// <b>The source rule lives in <see cref="RequestFirstOwnSourceProcessor"/>.</b> OpenTelemetry's
/// <see cref="SamplingParameters"/> carry no ActivitySource name, so this sampler decides by kind (own-source roots
/// fall to <c>backgroundRatio</c> here) and that processor, added to the same provider, raises an own-source root to
/// <c>requestRatio</c> in <c>OnStart</c>, before any child or log line can read its sampled flag.
/// </para>
/// <para>
/// <b>Not kept is <see cref="SamplingDecision.RecordOnly"/>, never <see cref="SamplingDecision.Drop"/></b>, exactly as
/// the distro's own samplers do: the span is not exported, but processors still see it, so Live Metrics and the
/// exporter's standard-metrics extraction keep counting every request and dependency.
/// </para>
/// <para>
/// <b>Sample rate.</b> Each kept span carries <c>microsoft.sample_rate</c> = ratio × 100 as a <see cref="double"/>,
/// the attribute name and type the distro's <c>RateLimitedSampler</c> stamps. Exporter 1.8.3 (distro 1.6.0) exports
/// it as a custom dimension only; <c>itemCount</c> still comes from <c>AzureMonitorOptions.SamplingRatio</c>
/// (1.0). Scale background counts in KQL by <c>100 / todouble(customDimensions["microsoft.sample_rate"])</c> until
/// the exporter release that maps the attribute to the envelope sample rate (1.11, unreleased at the time of
/// writing) is adopted.
/// </para>
/// <para>
/// The keep decision hashes the trace id with the same DJB2 score as the distro's samplers, so a trace kept at a
/// given ratio here is kept at that ratio by any other Application Insights–sampled service.
/// </para>
/// </remarks>
public sealed class RequestFirstSampler : Sampler
{
    /// <summary>Span attribute the Azure Monitor exporter reads the sample rate (percent) from.</summary>
    public const string SampleRateAttribute = "microsoft.sample_rate";

    internal const double FullRate = 100.0;

    private static readonly SamplingResult NotSampled = new(SamplingDecision.RecordOnly);

    private readonly double _requestRatio;
    private readonly double _backgroundRatio;
    private readonly double _requestRate;
    private readonly double _backgroundRate;
    private readonly SamplingResult _requestSampled;
    private readonly SamplingResult _backgroundSampled;
    private readonly SamplingResult _fullRateSampled;

    /// <param name="requestRatio">Share (0–1) of root Server spans kept.</param>
    /// <param name="backgroundRatio">Share (0–1) of every other root span kept.</param>
    public RequestFirstSampler(double requestRatio, double backgroundRatio)
    {
        if (!(requestRatio >= 0.0 && requestRatio <= 1.0))
        {
            throw new ArgumentOutOfRangeException(nameof(requestRatio), requestRatio, "Ratio must be between 0.0 and 1.0 (inclusive).");
        }

        if (!(backgroundRatio >= 0.0 && backgroundRatio <= 1.0))
        {
            throw new ArgumentOutOfRangeException(nameof(backgroundRatio), backgroundRatio, "Ratio must be between 0.0 and 1.0 (inclusive).");
        }

        _requestRatio = requestRatio;
        _backgroundRatio = backgroundRatio;
        _requestRate = requestRatio * 100.0;
        _backgroundRate = backgroundRatio * 100.0;
        _requestSampled = Sampled(_requestRate);
        _backgroundSampled = Sampled(_backgroundRate);
        _fullRateSampled = Sampled(FullRate);
        Description = $"RequestFirstSampler{{request={requestRatio},background={backgroundRatio}}}";
    }

    /// <inheritdoc />
    public override SamplingResult ShouldSample(in SamplingParameters samplingParameters)
    {
        var parent = samplingParameters.ParentContext;
        var hasParent = parent.TraceId != default && parent.SpanId != default;
        var parentSampled = (parent.TraceFlags & ActivityTraceFlags.Recorded) != 0;

        if (hasParent && !parent.IsRemote)
        {
            return parentSampled ? SampledLikeLocalParent(parent) : NotSampled;
        }

        if (hasParent && parentSampled)
        {
            return _fullRateSampled;
        }

        return samplingParameters.Kind is ActivityKind.Server or ActivityKind.Consumer
            ? Decide(samplingParameters.TraceId, _requestRatio, _requestSampled)
            : Decide(samplingParameters.TraceId, _backgroundRatio, _backgroundSampled);
    }

    /// <summary>The <c>Sprk.*</c> / <c>Spaarke.*</c> ActivitySources whose roots are units of work (ordinal).</summary>
    internal static bool IsOwnSource(string sourceName) =>
        sourceName.StartsWith("Sprk.", StringComparison.Ordinal)
        || sourceName.StartsWith("Spaarke.", StringComparison.Ordinal);

    /// <summary>Whether a trace with this id is kept at <paramref name="ratio"/> (DJB2 score below the ratio).</summary>
    internal static bool Keeps(ActivityTraceId traceId, double ratio) =>
        ratio >= 1.0 || (ratio > 0.0 && Djb2SampleScore(traceId) < ratio);

    private static SamplingResult Decide(ActivityTraceId traceId, double ratio, SamplingResult sampled) =>
        Keeps(traceId, ratio) ? sampled : NotSampled;

    /// <summary>
    /// A child of a sampled local span carries its parent's rate. The SDK puts the parent in
    /// <see cref="Activity.Current"/> when it starts a child, which is where the distro's sampler reads it too;
    /// when the parent is not current (an explicit parent context) the rate is unknown and 100 is stamped.
    /// </summary>
    private SamplingResult SampledLikeLocalParent(in ActivityContext parent)
    {
        var current = Activity.Current;
        if (current is null || current.SpanId != parent.SpanId || current.TraceId != parent.TraceId
            || current.GetTagItem(SampleRateAttribute) is not double rate)
        {
            return _fullRateSampled;
        }

        if (rate == _requestRate)
        {
            return _requestSampled;
        }

        if (rate == _backgroundRate)
        {
            return _backgroundSampled;
        }

        return rate == FullRate ? _fullRateSampled : Sampled(rate);
    }

    private static SamplingResult Sampled(double rate) =>
        new(SamplingDecision.RecordAndSample, new[] { new KeyValuePair<string, object>(SampleRateAttribute, rate) });

    /// <summary>
    /// The DJB2 score (0–1) of the trace id's upper-case hex form — the algorithm of the exporter's internal
    /// <c>SamplerUtils.DJB2SampleScore</c>, computed without allocating the hex string.
    /// </summary>
    private static double Djb2SampleScore(ActivityTraceId traceId)
    {
        Span<byte> bytes = stackalloc byte[16];
        traceId.CopyTo(bytes);

        var hash = 5381;
        unchecked
        {
            foreach (var b in bytes)
            {
                hash = (hash << 5) + hash + UpperHexDigit(b >> 4);
                hash = (hash << 5) + hash + UpperHexDigit(b & 0xF);
            }
        }

        hash = hash == int.MinValue ? int.MaxValue : Math.Abs(hash);
        return (double)hash / int.MaxValue;
    }

    private static int UpperHexDigit(int nibble) => nibble < 10 ? '0' + nibble : 'A' + nibble - 10;
}
