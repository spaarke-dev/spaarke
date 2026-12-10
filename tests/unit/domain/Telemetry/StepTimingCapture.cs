using System.Diagnostics.Metrics;
using Sprk.Bff.Api.Telemetry;

namespace Sprk.Bff.Api.Tests.Telemetry;

/// <summary>
/// bff-performance-r1 task 004 — listens to ONE <see cref="CommunicationTelemetry"/> instance's <c>bff.step.duration</c> histogram
/// (filtered on that instance's Meter, so a parallel test's measurements are never mixed in) and keeps what it recorded.
/// With <paramref name="throwOnMeasurement"/> every measurement callback throws, as a faulted metrics listener would.
/// </summary>
internal sealed class StepTimingCapture : IDisposable
{
    internal sealed record Step(string Route, string Name, string Outcome, double Milliseconds, IReadOnlyList<string> TagKeys);

    private readonly MeterListener _listener = new();
    private readonly List<Step> _steps = [];

    public StepTimingCapture(CommunicationTelemetry telemetry, bool throwOnMeasurement = false)
    {
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if (ReferenceEquals(instrument.Meter, telemetry.Meter) && instrument.Name == CommunicationTelemetry.StepDurationMetricName)
                listener.EnableMeasurementEvents(instrument);
        };
        _listener.SetMeasurementEventCallback<double>((_, value, tags, _) =>
        {
            Faults += throwOnMeasurement ? 1 : 0;
            if (throwOnMeasurement)
                throw new InvalidOperationException("the metrics listener faulted");

            var all = new Dictionary<string, string?>();
            var keys = new List<string>();
            for (var i = 0; i < tags.Length; i++)
            {
                all[tags[i].Key] = tags[i].Value?.ToString();
                keys.Add(tags[i].Key);
            }

            lock (_steps) _steps.Add(new Step(all["route"]!, all["step"]!, all["outcome"]!, value, keys));
        });
        _listener.Start();
    }

    /// <summary>How many measurements reached a throwing listener.</summary>
    public int Faults { get; private set; }

    public IReadOnlyList<Step> Steps { get { lock (_steps) return _steps.ToList(); } }

    public IReadOnlyList<string> Names(string route) => Steps.Where(s => s.Route == route).Select(s => s.Name).ToList();

    public void Dispose() => _listener.Dispose();
}
