using System.Globalization;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Sprk.Bff.Api.Services.Rules.Intake.Gate;

/// <summary>Where in a source a fact was read: the source's id (a communication, document or feed event) and the character span. Ids and numbers only (ADR-015).</summary>
/// <param name="SourceRef">The id of the source the span is in (at most 200 characters).</param>
/// <param name="Start">The first character of the quoted span.</param>
/// <param name="Length">The length of the span.</param>
internal sealed record GroundingSpan(string SourceRef, int Start, int Length);

/// <summary>An extracted fact with its grounding. The value is client data: it is stored in the payload and never logged (ADR-015).</summary>
/// <param name="Name">The fact's name (an Action type's declared fact: <c>responsePeriodDays</c>, <c>affectedClaims</c>).</param>
/// <param name="Value">The extracted value as text.</param>
/// <param name="Span">Where it was read, or null for a fact a feed supplied as a field.</param>
internal sealed record ExtractedFact(string Name, string Value, GroundingSpan? Span = null);

/// <summary>One signal that produced (or corroborated) a candidate. A candidate cites every source that reported it.</summary>
/// <param name="Channel">The channel.</param>
/// <param name="SignalRef">The raw signal's id: a feed event id, a communication id, a request id. Never content.</param>
/// <param name="ReceivedOn">The date the signal arrived.</param>
internal sealed record CandidateSource(CandidateChannel Channel, string SignalRef, DateOnly ReceivedOn);

/// <summary>How the Action code was resolved.</summary>
/// <param name="ActionTypeCode">The Action type code (<c>US.PAT.OA.NONFINAL.MAILED</c>).</param>
/// <param name="Method">How it was resolved.</param>
/// <param name="Confidence">The interpreter's confidence in [0, 1] when <paramref name="Method"/> is <see cref="ResolutionMethod.Ai"/>; null otherwise.</param>
internal sealed record CandidateResolution(string ActionTypeCode, ResolutionMethod Method, double? Confidence = null);

/// <summary>The plan the engine would apply, from a dry-run evaluation (never an execution). Shown on the review card; the confirm evaluates afresh.</summary>
/// <param name="PlanJson">The plan, as <c>PlanJson</c> writes it.</param>
/// <param name="PlanHash">The plan's content hash.</param>
/// <param name="ReleaseId">The release the dry run evaluated under.</param>
internal sealed record ProposedPlan(string PlanJson, string PlanHash, string ReleaseId);

/// <summary>
/// The dedupe key of a candidate across channels (design 9.0 step 4): right + Action type code + office date. It is also the claim key the
/// store holds, so two channels reporting one event cannot create two candidates.
/// </summary>
/// <param name="RightId">The matched right.</param>
/// <param name="ActionTypeCode">The Action type code.</param>
/// <param name="OfficeDate">The office date of the Action (the date the office gives it, not the arrival date).</param>
internal sealed record CandidateKey(Guid RightId, string ActionTypeCode, DateOnly OfficeDate)
{
    /// <summary>What every claim key of a candidate starts with.</summary>
    internal const string ClaimPrefix = RulesEventColumns.CandidateKeyPrefix;

    /// <summary>What every claim key of <paramref name="rightId"/> starts with.</summary>
    internal static string ClaimPrefixOf(Guid rightId) => $"{ClaimPrefix}{rightId:N}:";

    /// <summary>The key as one string (<c>cand:{right:N}:{code}:{yyyyMMdd}</c>), at most 200 characters: the width of the claim column.</summary>
    public string ToClaimKey() => string.Create(CultureInfo.InvariantCulture,
        $"{ClaimPrefixOf(RightId)}{ActionTypeCode}:{OfficeDate.Year:D4}{OfficeDate.Month:D2}{OfficeDate.Day:D2}");

    /// <summary>Keys compare without the case of the code, as the claim column's key does.</summary>
    public bool Equals(CandidateKey? other) =>
        other is not null && RightId == other.RightId && OfficeDate == other.OfficeDate
        && string.Equals(ActionTypeCode, other.ActionTypeCode, StringComparison.OrdinalIgnoreCase);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(RightId, OfficeDate, StringComparer.OrdinalIgnoreCase.GetHashCode(ActionTypeCode));
}

/// <summary>A person's correction, stored beside the original (the labelled example task 501 exports and task 509 learns from).</summary>
/// <param name="CorrectedBy">The system user who corrected it.</param>
/// <param name="At">When.</param>
/// <param name="ActionTypeCode">The corrected Action type code, or null when unchanged.</param>
/// <param name="OfficeDate">The corrected office date, or null when unchanged.</param>
/// <param name="Facts">The facts corrections have set (the whole list), or null when none named facts.</param>
internal sealed record CandidateCorrection(Guid CorrectedBy, DateTimeOffset At, string? ActionTypeCode, DateOnly? OfficeDate, IReadOnlyList<ExtractedFact>? Facts);

/// <summary>Whose confirmation it was that ended without an Action, and when it was made: kept while the candidate waits again, for the notice to that person.</summary>
/// <param name="By">The system user who confirmed or corrected it.</param>
/// <param name="At">When.</param>
internal sealed record StoppedConfirmation(Guid By, DateTimeOffset At);

/// <summary>A Task the person left out with the confirmation, as the plan they were shown has it (task 408b-2). It is on the candidate's right.</summary>
/// <param name="RuleKey">The rule key of the Task.</param>
/// <param name="RuleVersion">The rule version that planned it.</param>
/// <param name="BlockId">The block it would belong to.</param>
/// <param name="MemberKey">Its member key, exactly as the plan spells it.</param>
/// <param name="SeenDueDate">The due date the person saw.</param>
/// <param name="Reason">The text of the person's reason; null when there is none, and once it is kept elsewhere (<see cref="CandidateTaskChoice.WithoutReasons"/>).</param>
internal sealed record CandidateLeftOutTask(
    string RuleKey, int RuleVersion, string BlockId, string MemberKey, DateOnly SeenDueDate,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Reason)
{
    /// <summary>Whether the person gave a reason. It stays when the text does not.</summary>
    public bool HasReason { get; init; } = Reason is not null;

    // The reason is not printed, and no date in the thread's culture.
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("RuleKey = ").Append(RuleKey).Append(", MemberKey = ").Append(MemberKey).Append(", HasReason = ").Append(HasReason);
        return true;
    }
}

/// <summary>
/// The Tasks a person left out with ONE confirmation (task 408b-2). It is stored in the write that makes the confirmation theirs, and names that confirmation: nobody else's, and
/// none before or after it, is taken for it. The recorder makes the choice row of the Action from it, before the Action is evaluated.
/// </summary>
/// <remarks>
/// Component justification (CLAUDE.md section 11). (1) Existing: the choice row (<c>RunRecorder.TaskChoice.cs</c>) is about an Action that is there; before that only this payload knows the
/// decision. (2) Extension: it is one more optional member of the payload. (3) Cost of doing nothing: a confirmation that is finished later has lost what was left out.
/// </remarks>
/// <param name="ChosenBy">The person: <see cref="DocketCandidate.DispositionedBy"/> of the confirmation.</param>
/// <param name="ChosenAt">When: its <see cref="DocketCandidate.DispositionedAt"/>.</param>
/// <param name="ActionEntry">The number of the Action it is about: its <see cref="DocketCandidate.ActionEntry"/>.</param>
/// <param name="Tasks">The Tasks. Empty when the person left out none and took over a confirmation that had left out some.</param>
/// <param name="NotTrusted">The row was read after somebody other than this application had last written it. Never taken away.</param>
internal sealed record CandidateTaskChoice(
    Guid ChosenBy, DateTimeOffset ChosenAt, int ActionEntry, IReadOnlyList<CandidateLeftOutTask> Tasks,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool NotTrusted = false)
{
    /// <summary>Whether it is part of the confirmation <paramref name="candidate"/> holds now, as this application stored it.</summary>
    internal bool IsOf(DocketCandidate candidate) =>
        !NotTrusted && ChosenBy != Guid.Empty && candidate.IsTerminal && candidate.DispositionedBy == ChosenBy && candidate.DispositionedAt == ChosenAt && candidate.ActionEntry == ActionEntry;

    /// <summary>
    /// The same choice without the text of a reason; that one was given stays (<see cref="CandidateLeftOutTask.HasReason"/>). What a candidate keeps when it ends: the text is needed only
    /// until the choice row has it, or until nothing can be recorded any more.
    /// </summary>
    internal CandidateTaskChoice WithoutReasons() => this with { Tasks = [.. Tasks.Select(task => task with { Reason = null })] };
}

/// <summary>Why the finishing of a confirmation was stopped, where the gate itself has to know the reason. The others are the resumer's.</summary>
internal static class CandidateStop
{
    internal const string RightGone = "right_gone";
    internal const string RightClosed = "right_closed";

    /// <summary>A person deleted the Action of the confirmation. The candidate waits again.</summary>
    internal const string ActionDeleted = "action_deleted";

    /// <summary>
    /// The create of the Action had begun and there is no Action: it is not known whether it was recorded or was deleted. The confirmation stands for a day, in
    /// which a late row still finishes it; then the candidate waits again.
    /// </summary>
    internal const string ActionNotFound = "action_not_found";

    /// <summary>Whether a person who decides after a stop for <paramref name="reason"/> asks for the Action to be recorded again, as the next entry.</summary>
    internal static bool AsksForNextEntry(string? reason) => reason is ActionDeleted or ActionNotFound;
}

/// <summary>
/// THE candidate Action (spaarke-rules-engine-r1 task 500; FR-28, FR-29; design 9, 9.0, 9.0a): the one contract every channel produces and
/// every disposition works on. Stored as one <c>sprk_event</c> row of catalog type <see cref="TypeCode"/> (the 300 intake columns
/// <c>sprk_intakechannel</c>, <c>sprk_confidenceband</c>, <c>sprk_candidateid</c>, <c>sprk_confirmationstate</c>, <c>sprk_sourcedocument</c>, and
/// this record as the JSON payload, <see cref="CandidatePayload"/>); no new table.
/// </summary>
/// <remarks>
/// <para><b>Never green.</b> <see cref="Band"/> is a <see cref="ConfidenceBand"/>, which has no Green member.</para>
/// <para><b>Owner.</b> <see cref="OwnerId"/> is the reviewer, kept in the payload; the row itself is owned like any record of its right. Set at the create (<c>CandidateDefaultReviewer</c>);
/// null while it needs one.
/// A candidate is read only by a caller who can read <see cref="RightId"/> (<see cref="CandidateDispositions.GetAsync"/>).</para>
/// </remarks>
internal sealed record DocketCandidate
{
    /// <summary>The catalog event type of a candidate row. Hard-wired (the catalog entry is created with the adapter, see the task notes).</summary>
    internal const string TypeCode = RulesEventColumns.CandidateTypeCode;

    /// <summary>The longest Action type code (fits the claim key's 200 characters with the key's other parts).</summary>
    internal const int ActionCodeMaxLength = 100;

    /// <summary>The longest source id and grounding source reference.</summary>
    internal const int RefMaxLength = 200;

    /// <summary>The room the payload always keeps for <see cref="StopReason"/>.</summary>
    internal const int StopReasonMaxLength = 40;

    /// <summary>The most Actions one candidate can have had, one after the other (<see cref="ActionEntry"/>).</summary>
    internal const int MaxActionEntries = 20;

    private static readonly Regex CodePattern = new("^[A-Za-z0-9][A-Za-z0-9._-]*$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    /// <summary>The candidate's id (also <c>sprk_candidateid</c>; the recorder's claim key).</summary>
    public required Guid Id { get; init; }

    /// <summary>The matched right. A candidate always names one: an item with no right is the intake harness's, not a candidate.</summary>
    public required Guid RightId { get; init; }

    /// <summary>How well the right matched.</summary>
    public RightMatch RightMatch { get; init; } = RightMatch.Exact;

    /// <summary>The resolved Action code and how it was resolved.</summary>
    public required CandidateResolution Resolution { get; init; }

    /// <summary>The office date of the Action.</summary>
    public required DateOnly OfficeDate { get; init; }

    /// <summary>The gate colour. Never green.</summary>
    public required ConfidenceBand Band { get; init; }

    /// <summary>Why the gate chose red (stable codes, <see cref="GateCodes"/>); empty for yellow.</summary>
    public IReadOnlyList<string> BandReasons { get; init; } = [];

    /// <summary>Every signal that reported it, in arrival order (at least one).</summary>
    public required IReadOnlyList<CandidateSource> Sources { get; init; }

    /// <summary>The extracted facts with grounding.</summary>
    public IReadOnlyList<ExtractedFact> Facts { get; init; } = [];

    /// <summary>The document the candidate was read from, when there is one (<c>sprk_sourcedocument</c>).</summary>
    public Guid? SourceDocumentId { get; init; }

    /// <summary>The dry-run plan, when the channel supplied one.</summary>
    public ProposedPlan? Plan { get; init; }

    /// <summary>Where it stands.</summary>
    public CandidateState State { get; init; } = CandidateState.Pending;

    /// <summary>The reviewer; null while the candidate needs one.</summary>
    public Guid? OwnerId { get; init; }

    /// <summary>The Action <c>sprk_event</c> the confirmation recorded (set once it is confirmed).</summary>
    public Guid? ActionEventId { get; init; }

    /// <summary>Who confirmed, corrected or dismissed it.</summary>
    public Guid? DispositionedBy { get; init; }

    /// <summary>When it was confirmed, corrected or dismissed.</summary>
    public DateTimeOffset? DispositionedAt { get; init; }

    /// <summary>
    /// The Actions of its type and date that were already on the right and that the person named when they confirmed it as a further one (task 500b); null for
    /// an ordinary confirmation. Part of the confirmation, with <see cref="DispositionedBy"/> and <see cref="DispositionedAt"/>.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<Guid>? KnownActionEventIds { get; init; }

    /// <summary>What the person left out with the confirmation (task 408b-2); null for none. Part of the confirmation, as <see cref="KnownActionEventIds"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CandidateTaskChoice? TaskChoice { get; init; }

    /// <summary>
    /// How often finishing its confirmation was tried without a person (task 500b), counted in the payload before each try; 0 again when a person confirms.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int FinishTries { get; init; }

    /// <summary>
    /// Why finishing its confirmation is not tried again without a person (<see cref="CandidateStop"/> or a code of the resumer, task 500b); null while it is, and after
    /// a person decides. A candidate that waits again because its Action is not there keeps the reason until then.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? StopReason { get; init; }

    /// <summary>
    /// Which of its Actions a confirmation records: 1, and one more each time a person decides again after a stop that says the one before is not there
    /// (<see cref="CandidateStop.AsksForNextEntry"/>). Nothing but that decision raises it.
    /// </summary>
    public int ActionEntry { get; init; } = 1;

    /// <summary>The number of the Action that the next decision of a person records. At the last one nothing is raised, so the recorder stops it again.</summary>
    [JsonIgnore]
    public int NextActionEntry => CandidateStop.AsksForNextEntry(StopReason) && ActionEntry < MaxActionEntries ? ActionEntry + 1 : ActionEntry;

    /// <summary>When the create of the Action of <see cref="ActionEntry"/> began, stored before it; null when none did, or Dataverse refused it.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? ActionBegun { get; init; }

    /// <summary>Set with <see cref="StopReason"/> on a candidate that waits again: the confirmation that was stopped.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StoppedConfirmation? StoppedConfirmation { get; init; }

    /// <summary>The candidate as the channels produced it, before a person's correction (without its plan; it never has an original of its own).</summary>
    public DocketCandidate? Original { get; init; }

    /// <summary>The person's correction, stored with <see cref="Original"/>.</summary>
    public CandidateCorrection? Correction { get; init; }

    /// <summary>The row version the store last wrote (optimistic concurrency); 0 before the first save.</summary>
    [JsonIgnore]
    public int Version { get; init; }

    /// <summary>The dedupe key of this candidate as it stands.</summary>
    [JsonIgnore]
    public CandidateKey Key => new(RightId, Resolution.ActionTypeCode, OfficeDate);

    /// <summary>Whether an office feed reported it, alone or with another channel. Such a candidate is shown one way, whatever is stored (task 500b).</summary>
    [JsonIgnore]
    public bool IsFromOfficeFeed => Sources.Any(s => s.Channel == CandidateChannel.OfficeFeed);

    /// <summary>The band as it is shown, and as a band filter means it: red for a candidate from an office feed, otherwise <see cref="Band"/>.</summary>
    [JsonIgnore]
    public ConfidenceBand ShownBand => IsFromOfficeFeed ? ConfidenceBand.Red : Band;

    /// <summary>Whether the candidate is over: confirmed, corrected or dismissed. A terminal candidate only gains sources.</summary>
    [JsonIgnore]
    public bool IsTerminal => State != CandidateState.Pending;

    /// <summary>
    /// Whether nothing is left to do: dismissed, or confirmed or corrected with its Action recorded. A finished candidate stays finished; "confirmed, no
    /// Action yet" is not finished.
    /// </summary>
    [JsonIgnore]
    public bool IsFinished => State == CandidateState.Dismissed || (IsTerminal && ActionEventId is not null);

    /// <summary>Whether a person confirmed or corrected it and its Action is not kept on it yet: "finishing".</summary>
    [JsonIgnore]
    public bool IsFinishing => IsTerminal && !IsFinished;

    /// <summary>Whether a confirmation of it was stopped and nobody has decided since. It is finishing, or it waits again.</summary>
    [JsonIgnore]
    public bool IsStopped => !IsFinished && StopReason is not null;

    /// <summary>Whether <paramref name="code"/> is a well-formed Action type code.</summary>
    internal static bool IsWellFormedCode(string? code) =>
        !string.IsNullOrEmpty(code) && code.Length <= ActionCodeMaxLength && CodePattern.IsMatch(code);

    /// <summary>Whether a source or grounding reference is usable (non-blank, within the column).</summary>
    internal static bool IsWellFormedRef(string? value) => !string.IsNullOrWhiteSpace(value) && value.Length <= RefMaxLength;
}
