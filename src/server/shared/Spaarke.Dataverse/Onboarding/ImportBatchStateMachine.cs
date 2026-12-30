namespace Spaarke.Dataverse.Onboarding;

/// <summary>
/// The answer to "may this batch move from one status to another" (<see cref="ImportBatchStateMachine.Check"/>).
/// </summary>
/// <param name="Allowed">True when the move is allowed.</param>
/// <param name="Code">The stable refusal code (<see cref="ImportBatchStateMachine.WrongStateCode"/>) when it is not; null when allowed.</param>
public readonly record struct ImportBatchTransitionCheck(bool Allowed, string? Code);

/// <summary>
/// The onboarding batch's state machine (spec FR-02): a pure function of the two statuses, with no I/O. It is the one owner of
/// which moves are allowed; the schema, a wizard or a form may preview a move but never enforce one (ADR-002).
/// </summary>
/// <remarks>
/// <para>Allowed moves (task 036 step 2, amended by D-ON-23):
/// Draft to Staged; Staged to Staged or Validated; Validated to Staged or Validated; Approved to Staged (a new extract voids the
/// approval); Loading to Loaded; Loaded to Verified; Verified to Baselining; every state from Staged through Baselining to Failed;
/// Loaded, Verified, Baselining and Released to Rolled back. Four moves are conditional. Validated to Approved, Approved to Loading
/// and Failed to Loading need the approval to hold (<see cref="ApprovedFieldsMatch"/>: the approval is linked and the approved
/// mapping version, report hash, trigger policy hash and fallback team equal the batch's own); for Validated to Approved the store asks it of the
/// row as the move writes it, for the two moves into Loading of the row as stored. Baselining to Released needs the baseline pass to
/// have completed and the counts the person confirmed to equal the stored ones (<see cref="BaselineConfirmed"/>). Baselining to
/// Baselining is a repeat, handled by the store (a no-op for equal inputs). Every other pair is refused.</para>
/// <para>Draft to Loading and Validated to Loading are refused on purpose: a load needs an approval. Verified to Released is refused
/// on purpose: Released is reachable only from Baselining (D-ON-23).</para>
/// </remarks>
public static class ImportBatchStateMachine
{
    /// <summary>The stable code (ADR-019) of every refused move.</summary>
    public const string WrongStateCode = "ONBOARDING_BATCH_WRONG_STATE";

    /// <summary>Every move that is allowed without a condition, as (from, to) pairs.</summary>
    private static readonly (ImportBatchStatus From, ImportBatchStatus To)[] UnconditionalMoves =
    [
        (ImportBatchStatus.Draft, ImportBatchStatus.Staged),
        (ImportBatchStatus.Staged, ImportBatchStatus.Staged),
        (ImportBatchStatus.Staged, ImportBatchStatus.Validated),
        (ImportBatchStatus.Validated, ImportBatchStatus.Staged),
        (ImportBatchStatus.Validated, ImportBatchStatus.Validated),
        (ImportBatchStatus.Approved, ImportBatchStatus.Staged),
        (ImportBatchStatus.Loading, ImportBatchStatus.Loaded),
        (ImportBatchStatus.Loaded, ImportBatchStatus.Verified),
        (ImportBatchStatus.Verified, ImportBatchStatus.Baselining),
        (ImportBatchStatus.Staged, ImportBatchStatus.Failed),
        (ImportBatchStatus.Validated, ImportBatchStatus.Failed),
        (ImportBatchStatus.Approved, ImportBatchStatus.Failed),
        (ImportBatchStatus.Loading, ImportBatchStatus.Failed),
        (ImportBatchStatus.Loaded, ImportBatchStatus.Failed),
        (ImportBatchStatus.Verified, ImportBatchStatus.Failed),
        (ImportBatchStatus.Baselining, ImportBatchStatus.Failed),
        (ImportBatchStatus.Loaded, ImportBatchStatus.RolledBack),
        (ImportBatchStatus.Verified, ImportBatchStatus.RolledBack),
        (ImportBatchStatus.Baselining, ImportBatchStatus.RolledBack),
        (ImportBatchStatus.Released, ImportBatchStatus.RolledBack),
    ];

    private static readonly HashSet<(ImportBatchStatus, ImportBatchStatus)> Unconditional = [.. UnconditionalMoves];

    /// <summary>
    /// The moves allowed only while the approval holds (<see cref="ApprovedFieldsMatch"/>): the approval itself (Validated to
    /// Approved, judged on the row as the move writes it), the load (Approved to Loading) and a failed load resuming (Failed to
    /// Loading), both judged on the row as stored. A load never starts on an approval that is missing or no longer matches.
    /// </summary>
    private static readonly (ImportBatchStatus From, ImportBatchStatus To)[] ApprovalConditionedMoves =
    [
        (ImportBatchStatus.Validated, ImportBatchStatus.Approved),
        (ImportBatchStatus.Approved, ImportBatchStatus.Loading),
        (ImportBatchStatus.Failed, ImportBatchStatus.Loading),
    ];

    /// <summary>The move allowed only on a condition: a batch is released only after the baseline pass, with its counts confirmed.</summary>
    private static readonly (ImportBatchStatus From, ImportBatchStatus To) BaselineConditionedMove =
        (ImportBatchStatus.Baselining, ImportBatchStatus.Released);

    /// <summary>
    /// The unconditional allowed moves, for tests and docs. Validated to Approved, Approved to Loading, Failed to Loading and
    /// Baselining to Released are not in it: they are conditional.
    /// </summary>
    public static IReadOnlyList<(ImportBatchStatus From, ImportBatchStatus To)> AllowedMoves => UnconditionalMoves;

    /// <summary>
    /// Whether the batch may move from <paramref name="from"/> to <paramref name="to"/>.
    /// </summary>
    /// <param name="from">The batch's current status.</param>
    /// <param name="to">The status asked for.</param>
    /// <param name="approvedFieldsMatch">Whether the approval holds (<see cref="ApprovedFieldsMatch"/>): for Validated to Approved over
    /// the row as the move writes it, for Approved to Loading and Failed to Loading over the row as stored. Read only for those three.</param>
    /// <param name="baselineConfirmed">Whether the baseline pass completed and the confirmed counts equal the stored ones
    /// (<see cref="BaselineConfirmed"/>). Read only for Baselining to Released.</param>
    /// <returns>Allowed, or refused with <see cref="WrongStateCode"/>. A value outside the enum is refused.</returns>
    public static ImportBatchTransitionCheck Check(
        ImportBatchStatus from, ImportBatchStatus to, bool approvedFieldsMatch = false, bool baselineConfirmed = false)
    {
        if (!Enum.IsDefined(from) || !Enum.IsDefined(to))
        {
            return Refused;
        }

        if (Unconditional.Contains((from, to)))
        {
            return Allowed;
        }

        if (approvedFieldsMatch && ApprovalConditionedMoves.Contains((from, to)))
        {
            return Allowed;
        }

        if ((from, to) == BaselineConditionedMove && baselineConfirmed)
        {
            return Allowed;
        }

        return Refused;
    }

    /// <summary>
    /// True when some move, unconditional or conditional, enters <paramref name="target"/>. A repeat of a completed transition is
    /// only recognised for a status that can be entered at all (nothing enters Draft).
    /// </summary>
    public static bool IsEnterable(ImportBatchStatus target) =>
        UnconditionalMoves.Any(move => move.To == target)
        || ApprovalConditionedMoves.Any(move => move.To == target)
        || BaselineConditionedMove.To == target;

    /// <summary>
    /// True when entering <paramref name="target"/> CLAIMS work that only one runner may own: Loading (the load). A repeat of a claim is
    /// never a no-op success, whatever its inputs, so two runners can never both believe they own it; it is refused.
    /// </summary>
    public static bool IsClaim(ImportBatchStatus target) => target == ImportBatchStatus.Loading;

    /// <summary>
    /// True for the moves allowed only while the approval holds: Validated to Approved, Approved to Loading and Failed to Loading. The
    /// store also checks, for these, that the approval's Decision Record is regarding this batch.
    /// </summary>
    internal static bool NeedsApproval(ImportBatchStatus from, ImportBatchStatus to) => ApprovalConditionedMoves.Contains((from, to));

    /// <summary>True when some move into <paramref name="target"/> is allowed only while the approval holds: Approved and Loading.</summary>
    internal static bool NeedsApproval(ImportBatchStatus target) => ApprovalConditionedMoves.Any(move => move.To == target);

    /// <summary>
    /// True when the batch still carries the approval its mapping version, report hash and trigger policy were approved under: every
    /// value is set, the approval's Decision Record is linked (<paramref name="approvalId"/>, <c>sprk_approval</c>), each approved
    /// value equals the batch's own, and the stored trigger policy still hashes to the approved <paramref name="triggerPolicyHash"/>.
    /// Anything missing is false (fail closed), and text of white space only is missing. The fallback team is the one value that may be
    /// absent: no chosen team matches no approved team.
    /// </summary>
    /// <param name="fallbackTeamId">The chosen team; null when the batch has none. The empty id stands for a value that names no team
    /// (<see cref="ImportBatchSnapshot.FallbackTeamId"/>) and matches nothing.</param>
    /// <param name="approvedFallbackTeamId">The approved team, in the same form.</param>
    public static bool ApprovedFieldsMatch(
        int? mappingVersion, int? approvedMappingVersion, string? reportHash, string? approvedReportHash,
        string? triggerPolicy, string? triggerPolicyHash, Guid? approvalId, Guid? fallbackTeamId, Guid? approvedFallbackTeamId) =>
        approvalId is { } approval
        && approval != Guid.Empty
        && mappingVersion is not null
        && approvedMappingVersion is not null
        && mappingVersion == approvedMappingVersion
        && !string.IsNullOrWhiteSpace(reportHash)
        && !string.IsNullOrWhiteSpace(approvedReportHash)
        && string.Equals(reportHash, approvedReportHash, StringComparison.OrdinalIgnoreCase)
        && !string.IsNullOrWhiteSpace(triggerPolicy)
        && !string.IsNullOrWhiteSpace(triggerPolicyHash)
        && string.Equals(PolicyHashOf(triggerPolicy), triggerPolicyHash, StringComparison.OrdinalIgnoreCase)
        && fallbackTeamId != Guid.Empty
        && fallbackTeamId == approvedFallbackTeamId;

    /// <summary>
    /// The hash of a stored trigger policy: SHA-256 of the UTF-8 bytes of <paramref name="canonicalPolicy"/> (the batch stores the
    /// canonical expanded policy, written once by the job at validate), as lowercase hex.
    /// </summary>
    /// <remarks>The one hash definition is <see cref="ImportTriggerPolicy.HashOfCanonicalJson"/> (task 040); this delegates to it. It
    /// hashes the stored text as it is, so a consumer that parses the text (<see cref="ImportTriggerPolicy.ParseApproved"/>) and gets
    /// the approved hash back has read exactly the canonical text that was approved.</remarks>
    public static string PolicyHashOf(string canonicalPolicy) => ImportTriggerPolicy.HashOfCanonicalJson(canonicalPolicy);

    /// <summary>
    /// True when the baseline pass completed (<paramref name="passCompletedOn"/> is set) and the counts a person confirmed
    /// (<paramref name="confirmedBaselined"/> N and <paramref name="confirmedWillRaise"/> M) equal the stored ones. Anything missing
    /// is false (fail closed): a release never goes ahead on a count nobody confirmed.
    /// </summary>
    public static bool BaselineConfirmed(
        DateTime? passCompletedOn, int? baselinedCount, int? willRaiseCount, int? confirmedBaselined, int? confirmedWillRaise) =>
        passCompletedOn is not null
        && baselinedCount is not null
        && willRaiseCount is not null
        && confirmedBaselined == baselinedCount
        && confirmedWillRaise == willRaiseCount;

    private static ImportBatchTransitionCheck Allowed => new(true, null);

    private static ImportBatchTransitionCheck Refused => new(false, WrongStateCode);
}
