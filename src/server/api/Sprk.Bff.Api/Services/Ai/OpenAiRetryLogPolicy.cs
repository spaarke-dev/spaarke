using System.ClientModel.Primitives;
using System.Diagnostics;

namespace Sprk.Bff.Api.Services.Ai;

/// <summary>
/// Logs one warning for every repeated attempt of a model call. The client library retries by itself (up to three times, after a timed-out attempt too) and says nothing, so a call that took
/// 516 s on dev left no trace of its second attempt (contracts-r2, 2026-12-30). This policy only watches: it sits inside the library's own retry policy and changes neither the number of
/// attempts nor the wait between them.
/// </summary>
/// <remarks>ADR-015: the deployment, attempt number, elapsed time and the status or exception type of the attempt before. Never the URL, a prompt, an answer or an exception message.</remarks>
internal sealed class OpenAiRetryLogPolicy(ILogger logger) : PipelinePolicy
{
    private sealed class Attempts
    {
        public int Count;
        public long StartedAt;
        public string Last = "none";
    }

    public override void Process(PipelineMessage message, IReadOnlyList<PipelinePolicy> pipeline, int currentIndex)
    {
        var attempts = Begin(message);
        try
        {
            ProcessNext(message, pipeline, currentIndex);
            End(message, attempts);
        }
        catch (Exception ex)
        {
            attempts.Last = ex.GetType().Name;
            throw;
        }
    }

    public override async ValueTask ProcessAsync(PipelineMessage message, IReadOnlyList<PipelinePolicy> pipeline, int currentIndex)
    {
        var attempts = Begin(message);
        try
        {
            await ProcessNextAsync(message, pipeline, currentIndex).ConfigureAwait(false);
            End(message, attempts);
        }
        catch (Exception ex)
        {
            attempts.Last = ex.GetType().Name;
            throw;
        }
    }

    private Attempts Begin(PipelineMessage message)
    {
        if (!message.TryGetProperty(typeof(Attempts), out var stored) || stored is not Attempts attempts)
        {
            attempts = new Attempts { StartedAt = Stopwatch.GetTimestamp() };
            message.SetProperty(typeof(Attempts), attempts);
        }

        if (++attempts.Count > 1)
        {
            logger.LogWarning(
                "OpenAI call retried: deployment {Deployment}, attempt {Attempt}, {ElapsedSeconds:F0} s since the first attempt began; the attempt before ended with {PreviousOutcome}",
                DeploymentOf(message.Request.Uri), attempts.Count, Stopwatch.GetElapsedTime(attempts.StartedAt).TotalSeconds, attempts.Last);
        }

        return attempts;
    }

    private static void End(PipelineMessage message, Attempts attempts) => attempts.Last = $"status {message.Response?.Status}";

    /// <summary>The path segment after <c>deployments</c>, the only part of the URL that is logged.</summary>
    private static string DeploymentOf(Uri? uri)
    {
        var segments = uri?.Segments ?? [];
        var at = Array.FindIndex(segments, s => string.Equals(s, "deployments/", StringComparison.OrdinalIgnoreCase));
        return at >= 0 && at + 1 < segments.Length ? segments[at + 1].TrimEnd('/') : "unknown";
    }
}
