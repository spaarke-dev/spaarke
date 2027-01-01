using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Sprk.Bff.Api.Services.Intake.Engine;

namespace Sprk.Bff.Api.Services.Intake.Harnesses.Docketing;

/// <summary>
/// spaarke-rules-engine-r1 task 511: the staged result of the docketing match step, content-addressed (the name carries the SHA-256 of the
/// exact bytes) under <c>{runId}/in/docketing/</c>, as the NDA harness stages its edit plan.
/// </summary>
internal static class DocketingStaging
{
    internal const string MatchStep = "match";
    internal const string MatchKind = "docketing-match";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>Writes the result and returns its blob name; null when a blob already at that name is not these bytes.</summary>
    internal static async Task<string?> WriteAsync(
        IntakeEngineStaging staging, Guid runId, string step, int subject, DocketingResult result, CancellationToken ct)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(result, Json);
        var sha = Sha256Hex(bytes);
        var blob = Prefix(runId, step, subject) + sha + ".json";
        if (!await staging.CreateIfAbsentAsync(blob, BinaryData.FromBytes(bytes), IntakeEngineStaging.JsonContentType, ct).ConfigureAwait(false)
            && await staging.ReadInputAsync(runId, blob, ct).ConfigureAwait(false) is var existing
            && (existing is null || Sha256Hex(existing.ToArray()) != sha))
        {
            return null;
        }

        return blob;
    }

    /// <summary>
    /// The result <paramref name="reference"/> names: null when the reference is not this run's content-addressed blob of the step, the
    /// blob is missing, its bytes do not hash to the recorded SHA-256, or an item is not whole: an Action or office date without a right, or a
    /// reason that several rights match without those rights.
    /// </summary>
    internal static async Task<DocketingResult?> ReadAsync(
        IntakeEngineStaging staging, Guid runId, string step, int subject, string reference, CancellationToken ct)
    {
        var prefix = Prefix(runId, step, subject);
        if (!reference.StartsWith(prefix, StringComparison.Ordinal) || !reference.EndsWith(".json", StringComparison.Ordinal))
        {
            return null;
        }

        var sha = reference[prefix.Length..^".json".Length];
        if (sha.Length != 64 || !sha.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f'))
        {
            return null;
        }

        var bytes = await staging.ReadInputAsync(runId, reference, ct).ConfigureAwait(false);
        if (bytes is null || Sha256Hex(bytes.ToArray()) != sha)
        {
            return null;
        }

        try
        {
            var result = bytes.ToObjectFromJson<DocketingResult>(Json);
            return result is { Version: DocketingResult.CurrentVersion, Items: not null } && result.Items.All(IsWhole) ? result : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool IsWhole(DocketingItem? item) =>
        item is { RightId: not null, AmongRightIds: null }
            or { ActionTypeCode: null, OfficeDate: null, AmongRightIds: null, Reason: not null and not DocketingReasons.RightAmbiguous }
            or { RightId: null, ActionTypeCode: null, OfficeDate: null, AmongRightIds.Count: > 1, Reason: DocketingReasons.RightAmbiguous };

    private static string Prefix(Guid runId, string step, int subject) =>
        $"{runId:D}/in/docketing/{IntakeSubjectKeys.Scope(step, subject)}-";

    private static string Sha256Hex(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
}
