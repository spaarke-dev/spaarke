using System.Text.Json;
using System.Text.Json.Serialization;

namespace Sprk.Bff.Api.Services.Rules.Intake.Gate;

/// <summary>
/// The JSON payload of a candidate row (spaarke-rules-engine-r1 task 500: "using the 300 intake columns and a JSON payload"). One shape
/// everywhere: the store writes it, the reader reads it, a size check refuses a candidate that would not fit (the task's escalation
/// trigger: a payload over the column's limit is never truncated or split).
/// </summary>
/// <remarks>
/// <para><b>Column.</b> <c>sprk_event.sprk_candidatepayload</c> (task 500b): field-secured, <see cref="MaxLength"/> wide. The stored form
/// (<see cref="SerializeStored"/>) is the candidate with its version, the store's own counter. A realistic candidate (a dozen grounded facts and a
/// four-Task plan) is 4 to 12 KB (see <c>CandidatePayloadTests</c>).</para>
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

    /// <summary>What the column holds: the candidate and its <see cref="DocketCandidate.Version"/>.</summary>
    internal static string SerializeStored(DocketCandidate candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        return JsonSerializer.Serialize(new Stored(candidate.Version, candidate), Options);
    }

    /// <summary>Reads what <see cref="SerializeStored"/> wrote, with its version; null when it is not that (fail closed).</summary>
    internal static DocketCandidate? TryParseStored(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try
        {
            return JsonSerializer.Deserialize<Stored>(json, Options) is { Version: > 0, Candidate: { } candidate } stored && IsDefined(candidate)
                ? candidate with { Version = stored.Version }
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Whether the candidate's stored form fits <see cref="MaxLength"/>, whatever its version becomes. It is measured at its longest: the answer is the same for
    /// either right match and for either of the two reasons the review card shows as one, and for a candidate from an office feed also for either band. What
    /// is written later is counted in as well, whether it is there yet or not: the reviewer, the decision with its person and time, the Action's id, the tries, the
    /// stop with its confirmation, and the begun create. So a candidate that was taken in can always be decided and finished.
    /// </summary>
    internal static bool Fits(DocketCandidate candidate) => SerializeStored(Longest(candidate) with
    {
        Version = int.MaxValue,
        State = LongestState,
        OwnerId = Guid.Empty,
        DispositionedBy = Guid.Empty,
        DispositionedAt = DateTimeOffset.MaxValue,
        ActionEventId = Guid.Empty,
        FinishTries = 99,
        StopReason = new string('x', DocketCandidate.StopReasonMaxLength),
        StoppedConfirmation = new StoppedConfirmation(Guid.Empty, DateTimeOffset.MaxValue),
        ActionEntry = DocketCandidate.MaxActionEntries,
        ActionBegun = DateTimeOffset.MaxValue,
    }).Length <= MaxLength;

    private static readonly CandidateState LongestState = Enum.GetValues<CandidateState>().MaxBy(s => s.ToString().Length);

    private static DocketCandidate Longest(DocketCandidate candidate) => candidate with
    {
        RightMatch = RightMatch.Exact,
        Band = candidate.IsFromOfficeFeed ? ConfidenceBand.Yellow : candidate.Band,
        BandReasons = candidate.IsFromOfficeFeed || candidate.BandReasons.Any(OneOnTheCard.Contains) ? [.. candidate.BandReasons.Except(OneOnTheCard), .. OneOnTheCard] : candidate.BandReasons,
        Original = candidate.Original is { } original ? Longest(original) : null,
    };

    private static readonly string[] OneOnTheCard = [GateCodes.RightMatchWeak, GateCodes.SignalTrustRed];

    private sealed record Stored(int Version, DocketCandidate? Candidate);

    // Enums travel by name and a number is refused (a stored "band":100000000 must not become a band that does not exist, least of all Green);
    // every enum member that survived parsing must also be a defined one, in the candidate and in its original. A null where the contract has a value is
    // refused by the options, and here for the members of a list, which the options do not look at.
    private static bool IsDefined(DocketCandidate candidate) =>
        candidate.Sources.All(s => s is not null)
        && candidate.Facts.All(f => f is not null)
        && candidate.BandReasons.All(r => r is not null)
        && candidate.Correction?.Facts?.All(f => f is not null) != false
        && Enum.IsDefined(candidate.Band)
        && Enum.IsDefined(candidate.State)
        && Enum.IsDefined(candidate.RightMatch)
        && Enum.IsDefined(candidate.Resolution.Method)
        && candidate.Sources.All(s => Enum.IsDefined(s.Channel))
        && candidate.ActionEntry is >= 1 and <= DocketCandidate.MaxActionEntries
        && candidate.StoppedConfirmation?.By != Guid.Empty
        && KnownActionsAreDefined(candidate)
        && TaskChoiceIsDefined(candidate)
        && (candidate.Original is null || IsDefined(candidate.Original));

    // Only a confirmation names the Actions that were there: at least one, each once.
    private static bool KnownActionsAreDefined(DocketCandidate candidate) =>
        candidate.KnownActionEventIds is not { } known
        || (candidate.State is CandidateState.Confirmed or CandidateState.Corrected
            && known.Count > 0 && !known.Contains(Guid.Empty) && known.Distinct().Count() == known.Count);

    // Only a confirmation has one. Whether it is this confirmation's is asked where it is used (CandidateTaskChoice.IsOf): a choice that is not does not make the row unusable.
    private static bool TaskChoiceIsDefined(DocketCandidate candidate) =>
        candidate.TaskChoice is not { } choice
        || (candidate.State is CandidateState.Confirmed or CandidateState.Corrected && choice.Tasks.All(t => t is not null));

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = false, RespectNullableAnnotations = true };
        options.Converters.Add(new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false));
        return options;
    }
}
