using System.Text.Json;
using System.Text.Json.Serialization;

namespace Spaarke.Rules.Runs;

/// <summary>
/// What the BFF and the rules job (<c>src/server/services/Sprk.Rules.Job</c>) must agree on: job types, run kinds, blob paths and the
/// run manifest. It is here because the job may not reference the BFF, and two copies would drift.
/// </summary>
public static class RulesRunContract
{
    /// <summary>BFF to job, on the job's request queue.</summary>
    public const string RequestJobType = "RulesRun";

    /// <summary>Job to BFF, on the job's completion queue.</summary>
    public const string CompletionJobType = "RulesRunCompleted";

    /// <summary>A run that reads its manifest and does nothing else. It proves the host, the queues and the container.</summary>
    public const string NoopKind = "noop";

    /// <summary>The manifest version this code reads.</summary>
    public const int ManifestVersion = 1;

    /// <summary>The one idempotency key of a run (ADR-004): a run is started once, so the run id is enough.</summary>
    public static string IdempotencyKey(Guid runId) => $"rules-run-{runId:D}";

    /// <summary>
    /// The top folder a run's files are in, or null for a kind this code does not know. The storage account deletes files by folder
    /// (<c>rules-run-storage.bicep</c>): <c>previews/</c> after 23 days, <c>dockets/</c> after 83.
    /// </summary>
    public static string? FolderOf(string? kind) => kind switch
    {
        NoopKind => "previews",
        _ => null,
    };
}

/// <summary>The payload of a request message: ids and a hash only.</summary>
public sealed record RulesRunRequestPayload
{
    public required Guid RunId { get; init; }

    public required string Kind { get; init; }

    /// <summary>Lowercase hex SHA-256 of the staged manifest's bytes.</summary>
    public required string ManifestSha256 { get; init; }
}

/// <summary>The blobs of one run. Paths are always derived from the run, never taken from a message.</summary>
public sealed class RulesRunPaths
{
    private readonly string _root;

    public RulesRunPaths(string kind, Guid runId)
    {
        var folder = RulesRunContract.FolderOf(kind) ?? throw new ArgumentException("Unknown run kind.", nameof(kind));
        _root = $"{folder}/{runId:D}";
    }

    /// <summary>Written by the BFF before it sends the message.</summary>
    public string Manifest => $"{_root}/manifest.json";

    /// <summary>Written by the job once the completion message is sent.</summary>
    public string Completed => $"{_root}/completed.json";
}

/// <summary>What the BFF recorded about a run. The job does nothing for a message that has no matching manifest.</summary>
public sealed record RulesRunManifest
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    public required int Version { get; init; }

    public required Guid RunId { get; init; }

    public required string Kind { get; init; }

    public byte[] ToUtf8Json() => JsonSerializer.SerializeToUtf8Bytes(this, Json);

    /// <summary>The manifest, or null when the bytes are not one this code can read (bad JSON, an unknown field, another version).</summary>
    public static RulesRunManifest? TryParse(ReadOnlySpan<byte> utf8Json)
    {
        try
        {
            return JsonSerializer.Deserialize<RulesRunManifest>(utf8Json, Json) is { Version: RulesRunContract.ManifestVersion } manifest ? manifest : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
