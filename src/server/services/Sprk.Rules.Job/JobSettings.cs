namespace Sprk.Rules.Job;

/// <summary>The job's settings, all set by <c>infrastructure/bicep/modules/rules-job.bicep</c>. None is a secret.</summary>
internal sealed record JobSettings(
    string ClientId,
    string ServiceBusNamespace,
    string RequestQueue,
    string CompletionQueue,
    Uri ContainerUri)
{
    /// <summary>Reads the settings. The error names the missing settings, never a value.</summary>
    public static JobSettings Load(Func<string, string?> read)
    {
        var missing = new List<string>();
        string Required(string name)
        {
            var value = read(name);
            if (string.IsNullOrWhiteSpace(value))
            {
                missing.Add(name);
            }

            return value ?? string.Empty;
        }

        var clientId = Required("AZURE_CLIENT_ID");
        var serviceBus = Required("RULES_SERVICEBUS_FQDN");
        var requests = Required("RULES_REQUEST_QUEUE");
        var completions = Required("RULES_COMPLETION_QUEUE");
        var container = Required("RULES_RUNS_CONTAINER_URL");
        if (missing.Count > 0)
        {
            throw new InvalidOperationException("Missing settings: " + string.Join(", ", missing));
        }

        if (string.Equals(requests, completions, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("RULES_COMPLETION_QUEUE must not be the request queue.");
        }

        if (!Uri.TryCreate(container, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || uri.Query.Length > 0)
        {
            throw new InvalidOperationException("RULES_RUNS_CONTAINER_URL must be an https address without a query.");
        }

        return new JobSettings(clientId, serviceBus, requests, completions, uri);
    }
}
