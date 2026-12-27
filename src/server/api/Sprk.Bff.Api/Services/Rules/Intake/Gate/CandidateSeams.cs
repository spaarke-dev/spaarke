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
/// <param name="Band">Only this band.</param>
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

/// <summary>A page of candidates, oldest first. <see cref="HasMore"/> says whether rows follow the last one; a page that says so holds at least one.</summary>
internal sealed record CandidatePage(IReadOnlyList<DocketCandidate> Items, bool HasMore);

/// <summary>
/// Where candidates live: <c>sprk_event</c> rows of catalog type <see cref="DocketCandidate.TypeCode"/> (task 500), one row per candidate, the
/// payload <see cref="CandidatePayload"/>. The contract the dispositions and the intake rely on; the Dataverse adapter implements it in
/// <c>Services/Rules/Execution</c> (the only namespace the engine's write routes allow, <c>EngineEventWriterCallerGuardTests</c>) once the
/// write route and payload column are decided (task notes, open item).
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
/// so a late copy of a corrected Action is merged, not made new.</para>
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
    /// allowed); the reader checks again, from the candidate itself, the state, owner, band and age. A candidate carries no office, so the office
    /// is the store's answer.</para>
    /// <para>The store does not decide who may see a candidate: the reader checks every item (<see cref="ICandidateAccess"/>), so no count of the
    /// matching candidates is returned. A candidate's state, for the scope and for what is shown, is the payload's
    /// (<see cref="DocketCandidate.State"/> and <see cref="DocketCandidate.ActionEventId"/>), never a column copied from it.</para>
    /// </remarks>
    Task<CandidatePage> QueryAsync(CandidateQuery query, CancellationToken ct);
}

/// <summary>
/// Who may see a candidate (task 500): a caller who cannot read the matched right cannot see the candidate, and cannot tell it exists
/// (unified-access-control-r2 absent-record rule, the same stance as the fact resolver).
/// </summary>
internal interface ICandidateAccess
{
    /// <summary>Whether <paramref name="caller"/> can read <paramref name="rightId"/>.</summary>
    Task<bool> CanCallerReadAsync(Guid rightId, ClaimsPrincipal caller, CancellationToken ct);

    /// <summary>Whether the system user <paramref name="userId"/> can read <paramref name="rightId"/> (a reviewer must see what is assigned to them).</summary>
    Task<bool> CanUserReadAsync(Guid rightId, Guid userId, CancellationToken ct);
}

/// <summary>How recording a candidate's Action ended.</summary>
internal enum CandidateRecordState
{
    /// <summary>This call recorded the Action and enqueued its evaluation.</summary>
    Recorded,

    /// <summary>The candidate's Action was already recorded (an earlier call, or a concurrent one): nothing new was recorded or enqueued.</summary>
    AlreadyRecorded,

    /// <summary>Refused for good (<see cref="CandidateRecordResult.Code"/>).</summary>
    Refused,

    /// <summary>A check faulted: nothing was recorded; the caller retries.</summary>
    Unavailable,
}

/// <summary>The result of recording: state, the Action's <c>sprk_event</c> id (recorded or already holding the claim) and a stable code.</summary>
internal sealed record CandidateRecordResult(CandidateRecordState State, Guid? ActionEventId = null, string? Code = null);

/// <summary>
/// "Confirm executes the plan through the executor" (task 500, ADR-041): records the candidate's Action as an engine <c>sprk_event</c> and
/// enqueues <c>rules.evaluate</c> for it, so the plan is computed and executed by the evaluation job and the executor (task 402), the only path that
/// runs a plan (<c>EngineEventWriterCallerGuardTests.OnlyTheEvaluationJobRunsAPlan</c>). Never an endpoint-side plan run.
/// </summary>
/// <remarks>
/// <para><b>Once.</b> The claim is the candidate's id: the Action row holds <c>cand-action:{candidateId:N}</c> as its intent key, so a second
/// call, concurrent or later, finds the claim held and returns <see cref="CandidateRecordState.AlreadyRecorded"/> with the same Action id, and
/// enqueues nothing (the evaluation job is once per run in any case). The Action carries the candidate's current (possibly corrected) Action
/// type code and office date as its base date. No plan travels: the job evaluates afresh on the release in force, so the plan on the review card
/// is a preview (its hash is stored so a difference can be shown).</para>
/// <para>The adapter lives in <c>Services/Rules/Execution</c>, as <c>CompletionActionEnqueuer</c> does, because it uses the engine create route.</para>
/// </remarks>
internal interface ICandidateActionRecorder
{
    /// <summary>Records <paramref name="candidate"/>'s Action once and enqueues its evaluation.</summary>
    Task<CandidateRecordResult> RecordAsync(DocketCandidate candidate, string correlationId, CancellationToken ct);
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

    private static CandidateUnavailableException Unavailable() => new("No candidate store is registered.");
}

/// <summary>The recorder until its adapter is registered (Null Object, ADR-032): answers unavailable and records nothing.</summary>
internal sealed class UnavailableCandidateActionRecorder : ICandidateActionRecorder
{
    public Task<CandidateRecordResult> RecordAsync(DocketCandidate candidate, string correlationId, CancellationToken ct) =>
        Task.FromResult(new CandidateRecordResult(CandidateRecordState.Unavailable, null, GateCodes.Unavailable));
}

/// <summary>A collaborator of the gate is not available. Caught by the intake and the dispositions and turned into <see cref="GateCodes.Unavailable"/>; never escapes them.</summary>
internal sealed class CandidateUnavailableException(string message) : Exception(message);
