using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Spaarke.Rules.Runs;

namespace Sprk.Rules.Job;

/// <summary>
/// One request message: the Job Contract envelope (ADR-004 A2) with a payload of ids only. Anything else is refused, unknown fields included,
/// so nothing but ids and codes can reach the job through the queue.
/// </summary>
internal sealed partial record RunRequest(Guid JobId, Guid RunId, string Kind, string ManifestSha256, string CorrelationId)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    public RulesRunPaths Paths => new(Kind, RunId);

    /// <summary>Reads a message body. When it is refused, <paramref name="refusal"/> is a closed code and never part of the message.</summary>
    public static RunRequest? TryParse(ReadOnlySpan<byte> body, out string refusal)
    {
        Envelope? envelope;
        try
        {
            envelope = JsonSerializer.Deserialize<Envelope>(body, Json);
        }
        catch (JsonException)
        {
            envelope = null;
        }

        refusal = envelope switch
        {
            null or { Payload: null } => "not_an_envelope",
            { JobType: not RulesRunContract.RequestJobType } => "wrong_job_type",
            _ when RulesRunContract.FolderOf(envelope.Payload.Kind) is null => "unknown_kind",
            _ when envelope.JobId == Guid.Empty || envelope.Payload.RunId == Guid.Empty => "bad_id",
            _ when !Guid.TryParse(envelope.SubjectId, out var subject) || subject != envelope.Payload.RunId => "subject_mismatch",
            _ when envelope.IdempotencyKey != RulesRunContract.IdempotencyKey(envelope.Payload.RunId) => "bad_idempotency_key",
            _ when envelope.Payload.ManifestSha256 is not { } hash || !Sha256Hex().IsMatch(hash) => "bad_manifest_hash",
            _ when envelope.CorrelationId is not { } id || !SafeId().IsMatch(id) => "bad_correlation_id",
            _ => string.Empty,
        };

        return refusal.Length > 0
            ? null
            : new RunRequest(envelope!.JobId, envelope.Payload!.RunId, envelope.Payload.Kind, envelope.Payload.ManifestSha256, envelope.CorrelationId);
    }

    /// <summary>The completion message: the same envelope, ids and one code.</summary>
    public byte[] ToCompletion(string outcome, DateTimeOffset now) => JsonSerializer.SerializeToUtf8Bytes(
        new
        {
            JobId,
            JobType = RulesRunContract.CompletionJobType,
            SubjectId = RunId.ToString("D"),
            CorrelationId,
            IdempotencyKey = CompletionId,
            Attempt = 1,
            MaxAttempts = 1,
            Payload = new { RunId, Kind, Outcome = outcome },
            CreatedAt = now,
        },
        Json);

    /// <summary>The same for every delivery of a run, so the BFF can recognise a repeated completion.</summary>
    public string CompletionId => RulesRunContract.IdempotencyKey(RunId) + "-completed";

    [GeneratedRegex("^[0-9a-f]{64}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex Sha256Hex();

    [GeneratedRegex("^[A-Za-z0-9._:-]{1,128}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex SafeId();

    private sealed record Envelope
    {
        public required Guid JobId { get; init; }
        public required string JobType { get; init; }
        public required string SubjectId { get; init; }
        public required string CorrelationId { get; init; }
        public required string IdempotencyKey { get; init; }
        public int Attempt { get; init; }
        public int MaxAttempts { get; init; }
        public required RequestPayload Payload { get; init; }
        public DateTimeOffset CreatedAt { get; init; }

        // The BFF's JobContract writes this computed property too.
        public bool IsAtMaxAttempts { get; init; }
    }

    private sealed record RequestPayload
    {
        public required Guid RunId { get; init; }
        public required string Kind { get; init; }
        public required string ManifestSha256 { get; init; }
    }
}
