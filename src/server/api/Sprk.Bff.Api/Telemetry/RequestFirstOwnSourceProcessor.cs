using System.Diagnostics;
using OpenTelemetry;

namespace Sprk.Bff.Api.Telemetry;

/// <summary>
/// The ActivitySource half of the request-first root rule (#2158): a root span from one of our own sources
/// (<c>Sprk.*</c> / <c>Spaarke.*</c>) is a unit of work and is kept at <c>RequestRatio</c>, not at the
/// <c>BackgroundRatio</c> meant for parentless library spans. Added by <c>TelemetryModule</c> next to
/// <see cref="RequestFirstSampler"/>, on the same TracerProvider.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why a processor.</b> OpenTelemetry's <c>SamplingParameters</c> carry no ActivitySource name, so the sampler cannot
/// see it. The sampler never returns <c>Drop</c>, so every span reaches <see cref="OnStart"/>; there an own-source
/// root that the sampler left unsampled has its <see cref="ActivityTraceFlags.Recorded"/> flag set when its trace id
/// is kept at the larger of the two ratios. <c>OnStart</c> runs while the span is being started, before any child
/// span, outgoing <c>traceparent</c> or log line can read the flag, so children follow it and its logs survive
/// trace-based log sampling.
/// </para>
/// <para>
/// Only roots are changed: a span with a local parent follows that parent, as the sampler decides. A span whose
/// remote parent lacked the sampled flag counts as a root, as in the sampler, and is stamped at the larger ratio
/// even when the sampler already kept it at <c>BackgroundRatio</c> (its rate tag would otherwise understate the
/// share kept). A span whose remote parent had the sampled flag was kept at rate 100 by the sampler and is left
/// alone.
/// </para>
/// </remarks>
public sealed class RequestFirstOwnSourceProcessor : BaseProcessor<Activity>
{
    private readonly double _ratio;
    private readonly double _rate;

    /// <param name="requestRatio">Share (0–1) of units of work kept; the sampler's <c>requestRatio</c>.</param>
    /// <param name="backgroundRatio">The sampler's <c>backgroundRatio</c>, which already decided this span.</param>
    public RequestFirstOwnSourceProcessor(double requestRatio, double backgroundRatio)
    {
        // The sampler kept the span when its score was below backgroundRatio; the same score decides here, so the
        // span is kept at the larger ratio and that ratio is its sample rate.
        _ratio = Math.Max(requestRatio, backgroundRatio);
        _rate = _ratio * 100.0;
    }

    /// <inheritdoc />
    public override void OnStart(Activity data)
    {
        if (data.Parent is not null
            || (data.ParentSpanId != default && !data.HasRemoteParent)
            || IsKeptAtFullRate(data)
            || !RequestFirstSampler.IsOwnSource(data.Source.Name)
            || !RequestFirstSampler.Keeps(data.TraceId, _ratio))
        {
            return;
        }

        data.ActivityTraceFlags |= ActivityTraceFlags.Recorded;
        data.SetTag(RequestFirstSampler.SampleRateAttribute, _rate);
    }

    /// <summary>A remote parent that carried the sampled flag: the sampler kept the span at rate 100.</summary>
    private static bool IsKeptAtFullRate(Activity data) =>
        data.ParentSpanId != default
        && data.Recorded
        && data.GetTagItem(RequestFirstSampler.SampleRateAttribute) is double rate
        && rate == RequestFirstSampler.FullRate;
}
