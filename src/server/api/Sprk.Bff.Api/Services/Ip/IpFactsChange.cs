using System.Text.Json;
using System.Text.Json.Serialization;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>Which fact of a right a change request is about. The JSON name is the stored code.</summary>
public enum IpFactsChangeKind
{
    /// <summary>The filing date (<c>sprk_filingdate</c>).</summary>
    [JsonStringEnumMemberName("DATE")]
    FilingDate,

    /// <summary>The parent (<c>sprk_parentrightid</c>).</summary>
    [JsonStringEnumMemberName("PARENT")]
    Parent,

    /// <summary>The filing type (<c>sprk_filingtypeid</c>).</summary>
    [JsonStringEnumMemberName("FILING_TYPE")]
    FilingType,

    /// <summary>The national-phase entry date (<c>sprk_nationalphaseentrydate</c>).</summary>
    [JsonStringEnumMemberName("ENTRY_DATE")]
    EntryDate,

    /// <summary>The base date of the right's creating Action, while neither date of the right changed.</summary>
    [JsonStringEnumMemberName("ACTION_DATE")]
    ActionDate,

    /// <summary>The family (<c>sprk_familyid</c>). The request says that it changed, never from which family or to which.</summary>
    [JsonStringEnumMemberName("FAMILY")]
    Family,
}

/// <summary>A right the engine refused, or that could not get the corrected date: its id and the code. No text.</summary>
public sealed record IpRefusedRight(Guid RightId, string Code);

/// <summary>Where the follow-up of a change is: the pass it is in and how far that pass has come.</summary>
/// <param name="StartedOn">When the pass started, before it read anything: UTC, rounded down to the whole second (<see cref="StartingAt"/>).</param>
/// <param name="After">The last right the pass came to; null before the first one.</param>
/// <param name="NotAllCopied">True when the pass left a right without the corrected date, when a right that others take the date from got it too short a time
/// before (<see cref="IpFactsChangedJob.SettlesAfter"/>), when a younger correction of the same right was or may have been open, or when the setting of the copy was
/// off and a right waits for the date; null otherwise.</param>
/// <param name="NotAllAnswered">True when the pass went past a right the engine did not answer for; null otherwise.</param>
public sealed record IpFactsPlace(
    [property: JsonRequired] DateTimeOffset StartedOn, Guid? After = null, bool? NotAllCopied = null, bool? NotAllAnswered = null)
{
    /// <summary>The place of a pass that starts now. Rounded before its first use, so the engine gets the same start from memory and from the stored row. Down, so
    /// a pass never counts as started later than it did, and no row closes earlier for it.</summary>
    internal static IpFactsPlace StartingAt(DateTimeOffset now) => new(new DateTimeOffset(now.UtcTicks - (now.UtcTicks % TimeSpan.TicksPerSecond), TimeSpan.Zero));
}

/// <summary>
/// What a row of job type <see cref="Models.ProcessingJobType.IpFactsChanged"/> holds: which right changed, what changed, who changed it, the
/// filing date that was replaced, and how far the follow-up is. Ids, codes, that one date and the time a pass started; no other content (ADR-015), and
/// no list of the rights already handled.
/// </summary>
/// <param name="RightId">The changed right.</param>
/// <param name="Kinds">What changed: at least one, each once. One request can change the parent, the filing type and the filing date together.</param>
/// <param name="PersonId">The <c>systemuser</c> of the request's checked identity. Never taken from what a client sends.</param>
/// <param name="ReplacedDate">The filing date the right had before a change of kind <see cref="IpFactsChangeKind.FilingDate"/>; null when it had none,
/// and once the row is closed.</param>
/// <param name="Place">Where the follow-up is; null when its next run starts a new pass, and once the row is closed.</param>
/// <param name="Refused">The rights refused in the last pass, at most <see cref="MaxRefused"/>; null when there are none.</param>
/// <param name="MoreRefused">True when more rights were refused than <paramref name="Refused"/> holds; null otherwise.</param>
/// <param name="LastPassOn">When the last complete pass started, where the next one waits for some time after that: the row is old
/// (<see cref="IpFactsChangedJob.RareAfter"/>), only the setting of the copy holds it back (<see cref="WaitsForSetting"/>), or the engine did not answer for every
/// right (<see cref="IpFactsChangedJob.UnansweredInterval"/>). Null for any other row, while a pass is under way, and once the row is closed.</param>
/// <param name="NotCopied">The rights that the last kept copy found and that could not get the date, with the reason's code, at most
/// <see cref="MaxNotCopied"/>. The log has each right that was tried and did not get the date; for those that wait for the setting it has their count and the first 20
/// ids. The code <see cref="IpPctFilingDateCorrection.SettingOffCode"/> is there for all of them or for none: only while nothing but the setting holds the copy back.
/// Null when there are none, once the row is closed, and in a row that was stored before this member existed.</param>
public sealed record IpFactsChange(
    [property: JsonRequired] Guid RightId,
    [property: JsonRequired] IReadOnlyList<IpFactsChangeKind> Kinds,
    [property: JsonRequired] Guid PersonId,
    DateOnly? ReplacedDate = null,
    IpFactsPlace? Place = null,
    IReadOnlyList<IpRefusedRight>? Refused = null,
    bool? MoreRefused = null,
    DateTimeOffset? LastPassOn = null,
    IReadOnlyList<IpRefusedRight>? NotCopied = null)
{
    /// <summary>The most refused rights a row holds. Past it <see cref="MoreRefused"/> says that there are more.</summary>
    public const int MaxRefused = 100;

    /// <summary>The most rights without the date a row holds.</summary>
    public const int MaxNotCopied = 100;

    /// <summary>Whether the engine is told about every right that descends from the changed one too: with another filing date, parent or filing type. With another
    /// entry date, Action date or family only, it is told about the changed right alone: the rights filed under it keep the family they have.</summary>
    [JsonIgnore]
    public bool ReachesDescendants =>
        Kinds.Any(k => k is IpFactsChangeKind.FilingDate or IpFactsChangeKind.Parent or IpFactsChangeKind.FilingType);

    /// <summary>The copy found rights that would get the date if its setting were on, and nothing else was left over.</summary>
    internal bool CopyWaitsForSetting =>
        NotCopied is { Count: > 0 } rights && rights.All(r => r.Code == IpPctFilingDateCorrection.SettingOffCode);

    /// <summary>Only the setting of the copy holds the row back: the engine answered for every right in a pass that could have closed the row otherwise.</summary>
    internal bool WaitsForSetting => Place is null && CopyWaitsForSetting;

    /// <summary>The change without the rights that wait for the setting of the copy: something else holds the row back too.</summary>
    internal IpFactsChange WithoutSettingCode() => CopyWaitsForSetting ? this with { NotCopied = null } : this;

    /// <summary>The change with one more refused right, or, when it holds as many as it may, with the mark that there are more.</summary>
    public IpFactsChange WithRefused(Guid rightId, string code) =>
        Refused is { Count: >= MaxRefused } ? this with { MoreRefused = true } : this with { Refused = [.. Refused ?? [], new IpRefusedRight(rightId, code)] };

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        Converters = { new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false) },
    };

    /// <summary>The stored text (<c>sprk_payload</c>).</summary>
    public string ToContent()
    {
        if (!IsValid(this))
        {
            throw new InvalidOperationException("A change request names a right, a person and each changed fact once.");
        }

        return JsonSerializer.Serialize(this, Json);
    }

    /// <summary>Reads the stored text. False when it is not exactly this shape: the row is then not used.</summary>
    public static bool TryRead(string? content, out IpFactsChange? change)
    {
        change = null;
        if (string.IsNullOrWhiteSpace(content))
        {
            return false;
        }

        try
        {
            change = JsonSerializer.Deserialize<IpFactsChange>(content, Json);
        }
        catch (JsonException)
        {
            return false;
        }

        if (change is null || !IsValid(change))
        {
            change = null;
            return false;
        }

        return true;
    }

    private static bool IsValid(IpFactsChange change) =>
        change.RightId != Guid.Empty
        && change.PersonId != Guid.Empty
        && change.Kinds.Count > 0
        && change.Kinds.All(Enum.IsDefined)
        && change.Kinds.Distinct().Count() == change.Kinds.Count
        && (change.ReplacedDate is null || change.Kinds.Contains(IpFactsChangeKind.FilingDate))
        && AreValid(change.Refused, MaxRefused)
        && AreValid(change.NotCopied, MaxNotCopied);

    private static bool AreValid(IReadOnlyList<IpRefusedRight>? rights, int most) =>
        rights is null || rights.Count <= most && rights.All(r => r is not null && r.RightId != Guid.Empty && !string.IsNullOrWhiteSpace(r.Code));
}
