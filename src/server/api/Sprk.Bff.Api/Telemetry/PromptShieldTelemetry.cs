using System.Diagnostics.Metrics;
using Sprk.Bff.Api.Services.Ai.Safety;

namespace Sprk.Bff.Api.Telemetry;

/// <summary>
/// OpenTelemetry metrics for the Prompt Shield safety service (AIPU2-020).
///
/// Meter name: <c>Sprk.Bff.Api.AiSafety</c> — registered in <see cref="Infrastructure.DI.TelemetryModule"/>.
///
/// Emitted instruments:
///   - <c>ai_safety_prompt_shield_blocked_total</c>  Counter  — blocked requests by reason
///   - <c>ai_safety_prompt_shield_latency_ms</c>    Histogram — P50/P95/P99 latency per scan that ended before its time limit
///   - <c>ai_safety_prompt_shield_over_limit_total</c> Counter — scans without an answer in full at their time limit
///   - <c>ai_safety_sent_text_checks_total</c>      Counter  — checks of sent texts by route and outcome
///
/// Labels on blocked counter:
///   - <c>reason</c>: <c>user_injection</c> | <c>document_injection</c>
///
/// Labels on latency histogram:
///   - <c>outcome</c>: <c>blocked</c> | <c>safe</c> | <c>fail_open</c>
///   - <c>fail_open_cause</c>: <c>error</c> | <c>connection</c> | <c>auth</c> (task 230b) | <c>input</c> | <c>-</c> (when not fail-open).
///     A fail-open scan records ONE sample, outcome <c>fail_open</c> — never also <c>safe</c>. A scan over its limit records none.
///
/// Labels on over-limit counter:
///   - <c>limit_ms</c>: the time limit of the scan, in milliseconds
///
/// Labels on the sent-text counter:
///   - <c>route</c>: <c>saved</c> | <c>refine</c> | <c>dispatch</c>
///   - <c>outcome</c>: <c>allowed</c> | <c>refused</c> | <c>not_in_full</c> | <c>no_answer</c>
/// </summary>
public sealed class PromptShieldTelemetry : IDisposable
{
    public const string MeterName = "Sprk.Bff.Api.AiSafety";

    private readonly Meter _meter;
    private readonly Counter<long> _blockedTotal;
    private readonly Histogram<double> _latencyMs;
    private readonly Counter<long> _overLimitTotal;
    private readonly Counter<long> _sentTextChecks;

    public PromptShieldTelemetry()
    {
        _meter = new Meter(MeterName, "1.0.0");

        _blockedTotal = _meter.CreateCounter<long>(
            name: "ai_safety_prompt_shield_blocked_total",
            unit: "{request}",
            description: "Total number of requests blocked by Prompt Shield, by attack type.");

        _latencyMs = _meter.CreateHistogram<double>(
            name: "ai_safety_prompt_shield_latency_ms",
            unit: "ms",
            description: "Wall-clock latency of each Prompt Shield API scan that ended before its time limit.");

        _overLimitTotal = _meter.CreateCounter<long>(
            name: "ai_safety_prompt_shield_over_limit_total",
            unit: "{scan}",
            description: "Prompt Shield scans without an answer in full at their time limit, by limit.");

        _sentTextChecks = _meter.CreateCounter<long>(
            name: "ai_safety_sent_text_checks_total",
            unit: "{check}",
            description: "Checks of texts sent for a model outside the chat turn, by route and outcome.");
    }

    /// <summary>
    /// Records the outcome of a completed (non-fail-open) scan.
    /// </summary>
    public void RecordScan(PromptShieldResult result, double latencyMs)
    {
        if (result.IsBlocked)
        {
            var reason = result.BlockReason switch
            {
                PromptShieldBlockReason.UserInjection => "user_injection",
                PromptShieldBlockReason.DocumentInjection => "document_injection",
                _ => "unknown"
            };

            _blockedTotal.Add(1,
                new KeyValuePair<string, object?>("reason", reason));

            _latencyMs.Record(latencyMs,
                new KeyValuePair<string, object?>("outcome", "blocked"),
                new KeyValuePair<string, object?>("fail_open_cause", "-"));
        }
        else
        {
            _latencyMs.Record(latencyMs,
                new KeyValuePair<string, object?>("outcome", "safe"),
                new KeyValuePair<string, object?>("fail_open_cause", "-"));
        }
    }

    /// <summary>
    /// Records a fail-open outcome (service unavailable — request allowed through with warning).
    /// </summary>
    /// <param name="cause"><c>error</c>, <c>connection</c> (it ended while the request was on its way), <c>auth</c> (Content Safety refused the identity — task 230b), or <c>input</c> (the text was not accepted)</param>
    /// <param name="latencyMs">Elapsed time before the failure was detected.</param>
    public void RecordFailOpen(string cause, double latencyMs)
    {
        _latencyMs.Record(latencyMs,
            new KeyValuePair<string, object?>("outcome", "fail_open"),
            new KeyValuePair<string, object?>("fail_open_cause", cause));
    }

    /// <summary>
    /// Records a scan that had no answer in full at its time limit: the limit, not the time as if it were an answer's. The counter
    /// says only that the limit was reached. Such a scan can have a graver cause, so the counter can overlap with the outcomes
    /// <c>failed_open_input</c> and <c>failed_open_auth</c> of <c>ai.safety.shield_evaluations</c>.
    /// </summary>
    public void RecordOverLimit(TimeSpan limit) =>
        _overLimitTotal.Add(1, new KeyValuePair<string, object?>("limit_ms", (long)limit.TotalMilliseconds));

    /// <summary>Records one check of a sent text (<see cref="SentTextCheck"/>).</summary>
    internal void RecordSentText(SentTextRoute route, SentTextUse use) => _sentTextChecks.Add(1,
        new KeyValuePair<string, object?>("route", route switch
        {
            SentTextRoute.Saved => "saved",
            SentTextRoute.Refine => "refine",
            SentTextRoute.Dispatch => "dispatch",
            _ => throw new ArgumentOutOfRangeException(nameof(route), route, null),
        }),
        new KeyValuePair<string, object?>("outcome", use switch
        {
            SentTextUse.Allowed => "allowed",
            SentTextUse.Refused => "refused",
            SentTextUse.NotInFull => "not_in_full",
            _ => "no_answer",
        }));

    /// <inheritdoc/>
    public void Dispose() => _meter.Dispose();
}
