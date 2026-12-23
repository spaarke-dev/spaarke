using System.Text.Json;
using Azure;
using Azure.Messaging.ServiceBus;

namespace Sprk.Rules.Job;

/// <summary>
/// One JSON line per event on stdout, which the Container Apps environment sends to Log Analytics. Ids and codes only: an exception is logged
/// by its type, never its message, because a message can carry data.
/// </summary>
internal static class JsonLog
{
    // One process works on one message.
    private static volatile RunRequest? _current;

    /// <summary>The run whose ids go on every following line of this execution.</summary>
    public static void Follow(RunRequest? request) => _current = request;

    public static void Write(string level, string eventName, Dictionary<string, object?>? fields = null)
    {
        var line = new Dictionary<string, object?> { ["ts"] = DateTimeOffset.UtcNow, ["level"] = level, ["event"] = eventName };
        if (_current is { } request)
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

    /// <summary>An exception as its type and, for an Azure call, the service's closed code. Never its message.</summary>
    public static Dictionary<string, object?> Describe(Exception exception)
    {
        var fields = new Dictionary<string, object?> { ["exceptionType"] = exception.GetType().Name };
        switch (exception)
        {
            case RequestFailedException request:
                fields["status"] = request.Status;
                fields["errorCode"] = request.ErrorCode;
                break;
            case ServiceBusException bus:
                fields["errorCode"] = bus.Reason.ToString();
                break;
        }

        return fields;
    }

    /// <summary>The ADR-004 outcome of a message: Completed, Failed or Poisoned.</summary>
    public static void Outcome(string outcome, string code, int delivery) =>
        Write(outcome == "Completed" ? "information" : "error", "JobOutcome",
            new() { ["jobOutcome"] = outcome, ["outcomeCode"] = code, ["deliveryCount"] = delivery });
}
