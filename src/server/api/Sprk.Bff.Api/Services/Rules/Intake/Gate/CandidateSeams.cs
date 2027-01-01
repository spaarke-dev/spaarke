using System.Security.Claims;

namespace Sprk.Bff.Api.Services.Rules.Intake.Gate;

/// <summary>How a store write ended.</summary>
internal enum CandidateStoreOutcome
{
    /// <summary>The candidate was created: this call holds its key.</summary>
    Created,

    /// <summary>A candidate already holds the key; nothing was written. <see cref="CandidateStoreResult.Candidate"/> is the holder.</summary>
    KeyHeld,

    /// <summary>The candidate was replaced.</summary>
    Replaced,

    /// <summary>The candidate changed since it was read (<c>expectedVersion</c> is stale); nothing was written.</summary>
    Conflict,

    /// <summary>The candidate does not exist.</summary>
    NotFound,
}

/// <summary>The result of a store write. <see cref="Candidate"/> is the stored candidate (with its new version), or the key's holder for <see cref="CandidateStoreOutcome.KeyHeld"/>.</summary>
internal sealed record CandidateStoreResult(CandidateStoreOutcome Outcome, DocketCandidate? Candidate);

/// <summary>Which candidates a queue query asks for (task 501).</summary>
internal enum CandidateQueryScope
{
    /// <summary>Waiting: Pending, and Confirmed or Corrected with no Action id yet ("finishing").</summary>
    Open,

    /// <summary>Every candidate in state Corrected (the labelled examples).</summary>
    Corrected,

    /// <summary>
    /// Confirmed or Corrected with no Action id yet (task 500b): what is left to finish. And the Pending ones that a stopped confirmation left waiting
    /// (<see cref="DocketCandidate.IsStopped"/>): its people are still to be told. The store also meets the rows marked finished that were written in the
    /// last days, so a marker its payload does not bear out is refused and told as left out.
    /// </summary>
    Finishing,
}

/// <summary>
/// Where a row stands in the store's order: the day its earliest source was received, then its id (task 501). A query starts after one.
/// </summary>
internal sealed record CandidatePosition(DateOnly ReceivedOn, Guid Id)
{
    internal static CandidatePosition Of(DocketCandidate candidate) =>
        new(candidate.Sources.Count == 0 ? DateOnly.MinValue : candidate.Sources.Min(s => s.ReceivedOn), candidate.Id);
}

/// <summary>One page of the candidates (task 501). Every filter that is set must hold.</summary>
/// <param name="Scope">Which candidates.</param>
/// <param name="PageSize">The most candidates the page may hold (at least 1).</param>
/// <param name="After">The position of the last row already read, or null for the start.</param>
/// <param name="OwnerId">Only the candidates this system user owns.</param>
/// <param name="Band">Only this band, as it is shown (<see cref="DocketCandidate.ShownBand"/>).</param>
/// <param name="OfficeCode">Only candidates whose right is filed at this office (two-letter code). The candidate carries no office: the store resolves it from the right.</param>
/// <param name="ReceivedOnOrBefore">Only candidates whose earliest source was received on or before this day (age).</param>
internal sealed record CandidateQuery(
    CandidateQueryScope Scope,
    int PageSize,
    CandidatePosition? After = null,
    Guid? OwnerId = null,
    ConfidenceBand? Band = null,
    string? OfficeCode = null,
    DateOnly? ReceivedOnOrBefore = null);

/// <summary>
/// A page of candidates, oldest first. <see cref="HasMore"/> says whether rows follow the last one; a page that says so holds at least one.
/// <see cref="LeftOut"/> says that the store holds candidates it could not put in the answer: rows it refused, or open ones past the number it reads. It is
/// the store's state, whatever the query's owner, band, age or position; it tells neither how many nor which.
/// </summary>
internal sealed record CandidatePage(IReadOnlyList<DocketCandidate> Items, bool HasMore, bool LeftOut);

/// <summary>What a docketing administrator has to look at (task 500b): the stable words of <see cref="CandidateCase.Kind"/>.</summary>
internal static class CandidateCaseKind
{
    /// <summary>The candidate's row was deleted before the candidate was decided.</summary>
    internal const string Deleted = "deleted";

    /// <summary>A person confirmed the candidate, its Action is not recorded and it is not tried again (<see cref="DocketCandidate.IsStopped"/>). The reason is the stop's.</summary>
    internal const string ConfirmationStopped = "confirmationStopped";

    /// <summary>The candidate's row was changed and cannot be used. The reason is the row check's.</summary>
    internal const string RowRefused = "rowRefused";

    /// <summary>The stored reviewer cannot read the right.</summary>
    internal const string ReviewerCannotRead = "reviewerCannotRead";

    /// <summary>An office event joined the candidate after it was decided, and nobody could be told.</summary>
    internal const string EventNotTold = "eventNotTold";

    /// <summary>The Action of a confirmed candidate is not what was confirmed, so no Tasks are made from it. The reason says whether it was moved.</summary>
    internal const string ActionNotAsConfirmed = "actionNotAsConfirmed";

    /// <summary>
    /// What a person left out with the confirmation was not used as they left it (task 408b-2). The reason is a <c>TaskChoiceNotUsed</c>; somebody checks the Tasks of the Action.
    /// </summary>
    internal const string ChoiceNotUsed = "choiceNotUsed";

    /// <summary>
    /// An office's answer about the right could not be written for more than <c>ReviewQueueService.OfficeAnswerWaitDays</c> days (task 502). There is no candidate, and
    /// no reason. The review queue adds it; the store does not know it.
    /// </summary>
    internal const string OfficeAnswerWaiting = "officeAnswerWaiting";

    /// <summary>
    /// A close was not finished, or not as the person left it: one at which a person left out Tasks (task 408b-2), or an ordinary one (task 405as). The reason is a <c>CloseFinishCodes</c>, a <c>TaskChoiceNotUsed</c> or the recorder's
    /// code; somebody checks the closed Task (<see cref="CandidateCase.TaskId"/>) and what followed from it. There is no candidate. The review queue adds it; the store does not know it.
    /// </summary>
    internal const string CloseNotFinished = "closeNotFinished";
}

/// <summary>One case for a docketing administrator: ids and codes only.</summary>
/// <param name="CandidateId">The candidate. Null for <see cref="CandidateCaseKind.OfficeAnswerWaiting"/> and <see cref="CandidateCaseKind.CloseNotFinished"/>, which have none.</param>
/// <param name="Kind">A <see cref="CandidateCaseKind"/>.</param>
/// <param name="Reason">A stable code that says more, when there is one.</param>
/// <param name="RightId">The candidate's right, or the right the case is about.</param>
/// <param name="TaskId">The closed Task, only for <see cref="CandidateCaseKind.CloseNotFinished"/>.</param>
internal sealed record CandidateCase(Guid? CandidateId, string Kind, string? Reason, Guid RightId,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] Guid? TaskId = null);

/// <summary>Every case the store knows, whoever may read them. <see cref="LeftOut"/>: there are others, or may be, that it cannot name with their right.</summary>
internal sealed record CandidateCases(IReadOnlyList<CandidateCase> Cases, bool LeftOut);

/// <summary>
/// Where candidates live: <c>sprk_event</c> rows of catalog type <see cref="DocketCandidate.TypeCode"/> (task 500), one row per candidate, the
/// payload <see cref="CandidatePayload"/>. The contract the dispositions and the intake rely on; the Dataverse store implements it in
/// <c>Services/Rules/Execution</c>, the only namespace the engine's write routes allow (<c>EngineEventWriterCallerGuardTests</c>).
/// </summary>
/// <remarks>
/// <para><b>Claim.</b> <see cref="CreateAsync"/> holds the candidate's <see cref="CandidateKey.ToClaimKey"/> atomically (the intent-key
/// alternate key): of two concurrent creates of one key exactly one is <see cref="CandidateStoreOutcome.Created"/>; the other is
/// <see cref="CandidateStoreOutcome.KeyHeld"/> with the holder.</para>
/// <para><b>Version.</b> <see cref="ReplaceAsync"/> writes only when the stored version is <c>expectedVersion</c> (a conditional update on the
/// row version) and increments it; otherwise <see cref="CandidateStoreOutcome.Conflict"/>.</para>
/// <para><b>Key change.</b> A <see cref="ReplaceAsync"/> that changes the candidate's key (a correction of its Action type code or office date)
/// claims the new key atomically in the same write and releases the old one into the original-key lookup; when another candidate holds the new key
/// the write is <see cref="CandidateStoreOutcome.Conflict"/>. (The dispositions also check <see cref="FindByKeyAsync"/> first, to answer a code.)</para>
/// <para><b>Recorder.</b> <see cref="ICandidateActionRecorder"/> must answer the claim (<c>AlreadyRecorded</c>) before it refuses or fails for any
/// other reason: the dispositions hand a candidate back to Pending on a refusal and rely on there being no Action then.</para>
/// <para><b>Key lookup.</b> <see cref="FindByKeyAsync"/> matches a candidate's current key and its original key (before a correction), in any state,
/// so a late copy of a corrected Action is merged, not made new. When a stored row of the right cannot be used, its keys are not known: the lookup, a create and
/// a change of key throw <see cref="CandidateUnavailableException"/> for that right, never "free".</para>
/// <para><b>Finished stays finished.</b> A <see cref="ReplaceAsync"/> never makes a finished candidate (<see cref="DocketCandidate.IsFinished"/>) an unfinished
/// one.</para>
/// </remarks>
internal interface ICandidateStore
{
    /// <summary>The candidate with <paramref name="id"/>, or null.</summary>
    Task<DocketCandidate?> FindAsync(Guid id, CancellationToken ct);

    /// <summary>The candidate holding <paramref name="key"/> (current or original), in any state, or null.</summary>
    Task<DocketCandidate?> FindByKeyAsync(CandidateKey key, CancellationToken ct);

    /// <summary>Creates the candidate and holds its key.</summary>
    Task<CandidateStoreResult> CreateAsync(DocketCandidate candidate, CancellationToken ct);

    /// <summary>Replaces the candidate when its stored version is <paramref name="expectedVersion"/>.</summary>
    Task<CandidateStoreResult> ReplaceAsync(DocketCandidate candidate, int expectedVersion, CancellationToken ct);

    /// <summary>
    /// One page of the candidates <paramref name="query"/> asks for, after <see cref="CandidateQuery.After"/>. A store that cannot answer throws.
    /// </summary>
    /// <remarks>
    /// <para>The order is the earliest source received, then id (<see cref="CandidatePosition"/>).</para>
    /// <para>Owner, band, office and age may be answered from copied columns only when the answer cannot miss a waiting candidate (a superset is
    /// allowed); the band column holds the <see cref="DocketCandidate.ShownBand"/>. The reader checks again, from the candidate itself, the state,
    /// owner, band and age. A candidate carries no office, so the office
    /// is the store's answer.</para>
    /// <para>The store does not decide who may see a candidate: the reader checks every item (<see cref="ICandidateAccess"/>), so no count of the
    /// matching candidates is returned. A candidate's state, for the scope and for what is shown, is the payload's
    /// (<see cref="DocketCandidate.State"/> and <see cref="DocketCandidate.ActionEventId"/>), never a column copied from it.</para>
    /// </remarks>
    Task<CandidatePage> QueryAsync(CandidateQuery query, CancellationToken ct);

    /// <summary>
    /// What a docketing administrator has to look at (task 500b). The store does not decide who may see a case: the reader checks each one's right. A store that
    /// cannot answer throws.
    /// </summary>
    Task<CandidateCases> CasesAsync(CancellationToken ct);
}

/// <summary>
/// Who may see a candidate (task 500): a caller who cannot read the matched right cannot see the candidate, and cannot tell it exists
/// (unified-access-control-r2 absent-record rule, the same stance as the fact resolver).
/// </summary>
internal interface ICandidateAccess
{
    /// <summary>Whether <paramref name="caller"/> can read <paramref name="rightId"/>.</summary>
    Task<bool> CanCallerReadAsync(Guid rightId, ClaimsPrincipal caller, CancellationToken ct);

    /// <summary>
    /// Which of <paramref name="rightIds"/> <paramref name="caller"/> can read, asked together (task 500b): an entry for each; null is "not answered", which is
    /// never readable.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, bool?>> CanCallerReadManyAsync(IReadOnlyCollection<Guid> rightIds, ClaimsPrincipal caller, CancellationToken ct);

    /// <summary>
    /// Which of the Tasks <paramref name="taskIds"/> <paramref name="caller"/> can read, asked together (task 405as): an entry for each; null is "not answered", which is never readable.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, bool?>> CanCallerReadTasksAsync(IReadOnlyCollection<Guid> taskIds, ClaimsPrincipal caller, CancellationToken ct);

    /// <summary>
    /// Whether <paramref name="caller"/> may create an event under <paramref name="rightId"/>, by the check of the ordinary create (task 500b). Anything not known
    /// to allow is false.
    /// </summary>
    Task<bool> CanCallerRecordAsync(Guid rightId, ClaimsPrincipal caller, CancellationToken ct);

    /// <summary>
    /// The Actions of <paramref name="key"/>'s type and date that are already on its right and that <paramref name="caller"/> can read (task 500b): all of them,
    /// each once, oldest first. A list that is not known to be whole, or that is too long to answer, throws.
    /// </summary>
    Task<IReadOnlyList<Guid>> FindReadableActionsAsync(CandidateKey key, ClaimsPrincipal caller, CancellationToken ct);

    /// <summary>
    /// Whether the system user <paramref name="userId"/> may be the reviewer of a candidate of <paramref name="rightId"/>: an enabled, internal person who can read
    /// the right. It is asked for that user, whoever calls. False does not say why. When it cannot be told: <see cref="CandidateUnavailableException"/>.
    /// </summary>
    Task<bool> CanUserReadAsync(Guid rightId, Guid userId, CancellationToken ct);
}

/// <summary>How recording a candidate's Action ended.</summary>
internal enum CandidateRecordState
{
    /// <summary>This call recorded the Action and enqueued its evaluation.</summary>
    Recorded,

    /// <summary>The candidate's Action was already recorded (an earlier call, or a concurrent one): nothing new was recorded. Its evaluation is enqueued again.</summary>
    AlreadyRecorded,

    /// <summary>Refused for good (<see cref="CandidateRecordResult.Code"/>).</summary>
    Refused,

    /// <summary>A check faulted: nothing was recorded; the caller retries.</summary>
    Unavailable,

    /// <summary>
    /// Nothing was recorded, and it is not tried again without a person: the code is the <see cref="CandidateStop"/> the recorder has stored
    /// (<see cref="CandidateRecordResult.Stored"/>).
    /// </summary>
    Stopped,
}

/// <summary>The result of recording: state, the Action's <c>sprk_event</c> id (recorded or already holding the claim) and a stable code.</summary>
/// <param name="Stored">The candidate as the recorder has written it, when it did; its version is the one a next write has to name.</param>
internal sealed record CandidateRecordResult(CandidateRecordState State, Guid? ActionEventId = null, string? Code = null, DocketCandidate? Stored = null);

/// <summary>
/// "Confirm executes the plan through the executor" (task 500, ADR-041): records the candidate's Action as one <c>sprk_event</c> of origin System and
/// enqueues <c>rules.evaluate</c> for it, so the plan is computed and executed by the evaluation job and the executor (task 402), the only path that
/// runs a plan (<c>EngineEventWriterCallerGuardTests.OnlyTheEvaluationJobRunsAPlan</c>). Never an endpoint-side plan run.
/// </summary>
/// <remarks>
/// <para><b>Once.</b> The claim is the candidate's id: the Action row holds <c>cand-action:{candidateId:N}</c> as its intent key, so a second
/// call, concurrent or later, finds the claim held and returns <see cref="CandidateRecordState.AlreadyRecorded"/> with the same Action id. It enqueues
/// the evaluation again, because the first call may have ended before it did: the job runs once per Action and release (task 500b). The Action carries the candidate's current (possibly corrected) Action
/// type code and office date as its base date. No plan travels: the job evaluates afresh on the release in force, so the plan on the review card
/// is a preview (its hash is stored so a difference can be shown).</para>
/// <para><b>An Action that is gone</b> is not recorded again by itself, whoever calls: the recorder stops the confirmation (<see cref="CandidateRecordState.Stopped"/>),
/// and only a person's next decision asks for the next one (<see cref="DocketCandidate.ActionEntry"/>).</para>
/// <para><b>Tasks left out (task 408b-2).</b> <see cref="CandidateRecordState.Recorded"/> and <see cref="CandidateRecordState.AlreadyRecorded"/> also say that the candidate's
/// <see cref="DocketCandidate.TaskChoice"/> is not needed any more: the choice row of the Action was read back as the application's own, with the text of every reason the candidate still
/// had, or the choice is not used and a person is told. The caller takes that text out of the candidate on this answer. While it is not known, the answer is
/// <see cref="CandidateRecordState.Unavailable"/>.</para>
/// <para>The adapter lives in <c>Services/Rules/Execution</c>, as <c>CompletionActionEnqueuer</c> does, because it uses the engine create route.</para>
/// </remarks>
internal interface ICandidateActionRecorder
{
    /// <summary>Records <paramref name="candidate"/>'s Action once and enqueues its evaluation.</summary>
    Task<CandidateRecordResult> RecordAsync(DocketCandidate candidate, string correlationId, CancellationToken ct);

    /// <summary>
    /// Why <paramref name="candidate"/>'s right takes no Action now: <see cref="GateCodes.RightClosed"/>, or <see cref="GateCodes.NotFound"/> when the right is gone; null
    /// when it does, or when the candidate is confirmed and its Action is there. It says something about the right, so it is asked after the caller's own checks. A state
    /// that cannot be read is thrown, never "open".
    /// </summary>
    Task<string?> RightRefusalAsync(DocketCandidate candidate, CancellationToken ct);

    /// <summary>
    /// Why nothing can be left out with a confirmation by <paramref name="person"/> that would store <paramref name="next"/> (task 408b-2): <see cref="GateCodes.ChoiceTooLate"/> when
    /// the Action is there and may have been evaluated, <see cref="GateCodes.ChoiceOwnerNotDecided"/> when the create of the Action would find no owner, or
    /// <see cref="GateCodes.ChoiceUnavailable"/>; null when it can. Writes nothing.
    /// </summary>
    Task<string?> ChoiceRefusalAsync(DocketCandidate next, Guid person, CancellationToken ct);
}

/// <summary>
/// The store until its adapter is registered (Null Object, ADR-032): every call answers "unavailable", so the intake and the dispositions fail
/// closed with <see cref="GateCodes.Unavailable"/> and write nothing. Registered with <c>TryAdd</c>; the adapter's registration replaces it.
/// </summary>
internal sealed class UnavailableCandidateStore : ICandidateStore
{
    public Task<DocketCandidate?> FindAsync(Guid id, CancellationToken ct) => throw Unavailable();

    public Task<DocketCandidate?> FindByKeyAsync(CandidateKey key, CancellationToken ct) => throw Unavailable();

    public Task<CandidateStoreResult> CreateAsync(DocketCandidate candidate, CancellationToken ct) => throw Unavailable();

    public Task<CandidateStoreResult> ReplaceAsync(DocketCandidate candidate, int expectedVersion, CancellationToken ct) => throw Unavailable();

    public Task<CandidatePage> QueryAsync(CandidateQuery query, CancellationToken ct) => throw Unavailable();

    public Task<CandidateCases> CasesAsync(CancellationToken ct) => throw Unavailable();

    private static CandidateUnavailableException Unavailable() => new("No candidate store is registered.");
}

/// <summary>The recorder until its adapter is registered (Null Object, ADR-032): answers unavailable and records nothing.</summary>
internal sealed class UnavailableCandidateActionRecorder : ICandidateActionRecorder
{
    public Task<CandidateRecordResult> RecordAsync(DocketCandidate candidate, string correlationId, CancellationToken ct) =>
        Task.FromResult(new CandidateRecordResult(CandidateRecordState.Unavailable, null, GateCodes.Unavailable));

    public Task<string?> RightRefusalAsync(DocketCandidate candidate, CancellationToken ct) => throw new CandidateUnavailableException("No candidate recorder is registered.");

    public Task<string?> ChoiceRefusalAsync(DocketCandidate next, Guid person, CancellationToken ct) => throw new CandidateUnavailableException("No candidate recorder is registered.");
}

/// <summary>A collaborator of the gate is not available. Caught by the intake and the dispositions and turned into <see cref="GateCodes.Unavailable"/>; never escapes them.</summary>
internal sealed class CandidateUnavailableException(string message) : Exception(message);
