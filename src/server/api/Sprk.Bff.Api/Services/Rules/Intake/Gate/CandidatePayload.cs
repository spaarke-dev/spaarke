using System.Text.Json;
using System.Text.Json.Serialization;

namespace Sprk.Bff.Api.Services.Rules.Intake.Gate;

/// <summary>
/// The JSON payload of a candidate row (spaarke-rules-engine-r1 task 500: "using the 300 intake columns and a JSON payload"). One shape
/// everywhere: the store writes it, the reader reads it, a size check refuses a candidate that would not fit (the task's escalation
/// trigger: a payload over the column's limit is never truncated or split).
/// </summary>
/// <remarks>
/// <para><b>Which column is not decided.</b> Task 300 added no payload column: the intake group is channel, band, candidate id, source document
/// and confirmation state. The only generic text columns of <c>sprk_event</c> are <c>sprk_description</c> (2000, for people), <c>sprk_eventhistory</c>
/// and <c>sprk_recordsummary</c> (10000 each, other owners) and the engine's <c>sprk_fieldprovenance</c> (100000, a per-field stamp). A realistic
/// candidate (a dozen grounded facts and a four-Task plan) is 4 to 12 KB (see <c>CandidatePayloadTests</c>): too big for the first, borderline for
/// the second and third. <see cref="MaxLength"/> is the width the adapter's column must have; the task notes put the choice to the owner
/// (a new <c>sprk_candidatepayload</c> memo column in the 300 script is the recommendation).</para>
/// <para><b>Ids and client data.</b> The payload holds fact values and grounding spans (client data) and is never logged (ADR-015); a log line
/// names the candidate id, the band and a code.</para>
/// </remarks>
internal static class CandidatePayload
{
    /// <summary>The longest payload the store writes, in characters. The adapter's column must hold at least this.</summary>
    internal const int MaxLength = 100_000;

    private static readonly JsonSerializerOptions Options = CreateOptions();

    /// <summary>The candidate as JSON (the row version is not part of it).</summary>
    internal static string Serialize(DocketCandidate candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        return JsonSerializer.Serialize(candidate, Options);
    }

    /// <summary>Reads a payload; null when it is not a candidate (fail closed).</summary>
    internal static DocketCandidate? TryParse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try
        {
            var candidate = JsonSerializer.Deserialize<DocketCandidate>(json, Options);
            return candidate is not null && IsDefined(candidate) ? candidate : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Whether the candidate's payload fits <see cref="MaxLength"/>.</summary>
    internal static bool Fits(DocketCandidate candidate) => Serialize(candidate).Length <= MaxLength;

    // Enums travel by name and a number is refused (a stored "band":100000000 must not become a band that does not exist, least of all Green);
    // every enum member that survived parsing must also be a defined one, in the candidate and in its original.
    private static bool IsDefined(DocketCandidate candidate) =>
        Enum.IsDefined(candidate.Band)
        && Enum.IsDefined(candidate.State)
        && Enum.IsDefined(candidate.RightMatch)
        && Enum.IsDefined(candidate.Resolution.Method)
        && candidate.Sources.All(s => Enum.IsDefined(s.Channel))
        && (candidate.Original is null || IsDefined(candidate.Original));

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = false };
        options.Converters.Add(new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false));
        return options;
    }
}
