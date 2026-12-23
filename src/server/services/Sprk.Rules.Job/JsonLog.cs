using System.Text.Json;

namespace Sprk.Rules.Job;

/// <summary>
/// One JSON line per event on stdout, which the Container Apps environment sends to Log Analytics. Ids and codes only: an exception is logged
/// by its type, never its message, because a message can carry data.
/// </summary>
internal static class JsonLog
{
    private static readonly AsyncLocal<RunRequest?> Current = new();

    /// <summary>The run whose ids go on every following line of this execution.</summary>
    public static void Follow(RunRequest? request) => Current.Value = request;

    public static void Write(string level, string eventName, Dictionary<string, object?>? fields = null)
    {
        var line = new Dictionary<string, object?> { ["ts"] = DateTimeOffset.UtcNow, ["level"] = level, ["event"] = eventName };
        if (Current.Value is { } request)
        {
            line["correlationId"] = request.CorrelationId;
            line["jobId"] = request.JobId;
            line["runId"] = request.RunId;
            line["kind"] = request.Kind;
        }

        foreach (var (name, value) in fields ?? [])
        {
            line[name] = value;
        }

        Console.Out.WriteLine(JsonSerializer.Serialize(line));
    }

    /// <summary>The ADR-004 outcome of a message: Completed, Failed or Poisoned.</summary>
    public static void Outcome(string outcome, string code, int delivery) =>
        Write(outcome == "Completed" ? "information" : "error", "JobOutcome",
            new() { ["jobOutcome"] = outcome, ["outcomeCode"] = code, ["deliveryCount"] = delivery });
}
