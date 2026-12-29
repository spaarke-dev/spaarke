using System.Security.Claims;
using Microsoft.Extensions.Logging;
using Sprk.Bff.Api.Services.Rules.Evaluation.Ip;

namespace Sprk.Bff.Api.Services.Rules.Intake.Gate;

/// <summary>How a disposition ended.</summary>
internal enum DispositionOutcome
{
    /// <summary>This call applied the disposition.</summary>
    Applied,

    /// <summary>The candidate was already in the state the disposition asks for (a repeat or a concurrent call): nothing new was done.</summary>
    AlreadyDone,

    /// <summary>No such candidate, or the caller cannot read its right (indistinguishable).</summary>
    NotFound,

    /// <summary>The disposition does not apply to the candidate as it stands (<see cref="DispositionResult.Code"/>).</summary>
    Refused,

    /// <summary>The candidate changed while the disposition ran; nothing was applied twice. Retry.</summary>
    Conflict,

    /// <summary>
    /// A collaborator is not available. With a candidate that is finishing (<see cref="DocketCandidate.IsFinishing"/>), the decision is stored and its Action is not
    /// recorded yet; without a candidate, it is not known whether anything was applied.
    /// </summary>
    Unavailable,
}

/// <summary>The result of a disposition.</summary>
/// <param name="Outcome">How it ended.</param>
/// <param name="Candidate">The candidate as it now stands, when the caller may see it.</param>
/// <param name="Code">A stable code for anything but applied or already done.</param>
/// <param name="ActionEventId">For a confirm or a correct: the recorded Action's <c>sprk_event</c> id.</param>
/// <param name="ActionEventIds">With <see cref="GateCodes.ActionExists"/>: the Actions already there that the caller can read, oldest first. Empty when the call named some and none was found.</param>
/// <param name="RightDateColumn">With <see cref="GateCodes.DateOnRight"/>: the right's column the date is entered in (<see cref="IpCreatingActionBaseDate.RightDateColumnOf"/>).</param>
/// <param name="EarlierCorrectionStands">For a correct: another correction was stored before, and it is the one this result is about. The values of this call were not applied.</param>
internal sealed record DispositionResult(
    DispositionOutcome Outcome, DocketCandidate? Candidate = null, string? Code = null, Guid? ActionEventId = null, IReadOnlyList<Guid>? ActionEventIds = null,
    string? RightDateColumn = null, bool EarlierCorrectionStands = false);

/// <summary>What a person says with a confirm.</summary>
/// <param name="KnownActionEventIds">
/// The Actions of the candidate's type and date that are already on the right, when the person records a further one: all that the last answer named
/// (<see cref="DispositionResult.ActionEventIds"/>), in any order. Null or empty for none.
/// </param>
/// <param name="Version">The version of the card the person decided on. The route reads it and requires it.</param>
internal sealed record CandidateConfirmRequest(IReadOnlyList<Guid>? KnownActionEventIds, string? Version = null);

/// <summary>What a person changes on a candidate before confirming it. At least one of the first three members is set.</summary>
/// <param name="Version">As in <see cref="CandidateConfirmRequest"/>.</param>
/// <param name="ActionTypeCode">The right Action type code, or null to keep it.</param>
/// <param name="OfficeDate">The right office date, or null to keep it.</param>
/// <param name="Facts">The right facts (the whole list), or null to keep them.</param>
/// <param name="KnownActionEventIds">As in <see cref="CandidateConfirmRequest"/>, for the corrected type and date.</param>
internal sealed record CandidateCorrectionRequest(
    string? ActionTypeCode, DateOnly? OfficeDate, IReadOnlyList<ExtractedFact>? Facts, IReadOnlyList<Guid>? KnownActionEventIds = null, string? Version = null);

/// <summary>
/// The dispositions of a docket candidate (spaarke-rules-engine-r1 task 500; FR-28; ADR-041): confirm, correct, reassign, dismiss. A person
/// always confirms: nothing here is reachable from a channel, and no code path makes a candidate green.
/// </summary>
/// <remarks>
/// <para><b>Visibility.</b> Every call first reads the candidate as <c>caller</c>: a caller who cannot read the matched right gets
/// <see cref="DispositionOutcome.NotFound"/>, the same as for a candidate that does not exist, and nothing is changed (fail closed; a fault of
/// the access check is <see cref="DispositionOutcome.Unavailable"/>, never "readable"). Whether the caller may also CHANGE the candidate is the endpoint's
/// authorization (task 501, ADR-008).</para>
/// <para><b>Who may record (task 500b).</b> Confirm and correct ask, before their first write, whether the caller may create an event under the right, by the
/// ordinary create's check (<see cref="ICandidateAccess.CanCallerRecordAsync"/>, which the route asks too): <see cref="GateCodes.NotPermitted"/> otherwise.</para>
/// <para><b>Actions that are already there (task 500b).</b> A waiting candidate is recorded when the Actions of its type and date on the right that the caller
/// can read are exactly the ones the call names: none for an ordinary confirm, all of them for a further one, whose ids are then kept with the confirmation
/// (<see cref="DocketCandidate.KnownActionEventIds"/>). Each call looks again. Any other set, also ids named where none is found, writes nothing and is
/// answered with the set as it is now (<see cref="GateCodes.ActionExists"/>). The answer depends only on what the caller can read: an Action they cannot read
/// is not mentioned, named or not. A confirmation that is stored is finished without asking again.</para>
/// <para><b>A date of the right (task 500b).</b> The filing and the national phase entry are recorded by entering the date on the right. A waiting candidate of such a
/// type is not confirmed, and none is corrected to one: nothing is written (<see cref="GateCodes.DateOnRight"/>). It can be dismissed, or corrected to another type.</para>
/// <para><b>A closed right (task 500b).</b> Confirm and correct ask, after the caller's own checks and before their first write, whether the right takes an Action
/// (<see cref="ICandidateActionRecorder.RightRefusalAsync"/>): <see cref="GateCodes.RightClosed"/> otherwise, and nothing is written. The recorder asks again before it
/// creates. Reassign and dismiss do not ask, and a finished candidate keeps its answer.</para>
/// <para><b>An Action that is gone (task 500b).</b> A recorder that finds the confirmation's Action deleted, or not there after its create had begun, stops the
/// confirmation (<see cref="CandidateStop"/>): this call answers <see cref="DispositionOutcome.Conflict"/>, so the person reads the card again and sees why. A confirm or
/// a correct on that card records the next one: the write that marks the candidate raises <see cref="DocketCandidate.ActionEntry"/> when the stored reason, at the
/// version it is conditional on, says so. No number comes from the caller, and <see cref="FinishAsync"/> never makes that write.</para>
/// <para><b>Confirm executes once.</b> Three steps. (1) The conditional write that marks the candidate Confirmed is the exactly-once gate: it
/// succeeds for one caller only, and a dismissal that lands first wins, so nothing is recorded for a dismissed candidate. (2) The candidate's Action
/// is recorded and its evaluation enqueued through <see cref="ICandidateActionRecorder"/> (its claim is the candidate id). (3) The Action's id is kept
/// on the candidate. The evaluation job runs the plan through the executor (task 402); this class never runs a plan. A second confirm, concurrent or
/// later, finds the candidate already marked or finished and creates nothing: it answers <see cref="DispositionOutcome.AlreadyDone"/> with the same
/// Action id. A crash after (1) or (2), or a recorder that is unavailable, leaves the candidate marked without an Action id ("finishing"); the next
/// confirm resumes at (2), the claim gives it the one Action, and completes (3). One whose finishing was stopped (<see cref="DocketCandidate.StopReason"/>) is
/// first marked again, with that person and time and without the stop, so that it is tried again when (2) or (3) does not end. A recorder that refuses for good hands the candidate back to Pending.</para>
/// <para><b>The checked version.</b> Every disposition names the version the person decided on, which is also the one the caller's checks were made on. A candidate
/// with another version is <see cref="DispositionOutcome.Conflict"/> and nothing is written. That is asked where the call would decide something: of a Pending
/// candidate, and of one whose finishing was stopped, because confirming that one makes the caller its confirmer. A repeat of a decision that is stored
/// answers, or resumes, as above, whatever version it names; so does a reassign to the reviewer it already has.</para>
/// <para><b>Correct.</b> The corrected candidate is stored first (without a plan, since the plan was computed from the facts before; the original
/// and the correction beside it; the state is still Pending; a named fact without a span takes the span of the one fact of its name), then confirmed as above with state Corrected. The Action recorded is the corrected one. A correction that would give the candidate
/// the key of another candidate is refused (<see cref="GateCodes.KeyHeld"/>). A retry of a correct (the candidate is Corrected) resumes or answers
/// the first attempt's Action; its own values are not applied again (known limit: a retry with different values keeps the first attempt's).</para>
/// <para><b>Reassign</b> moves a Pending candidate to another reviewer, who must be able to read the right. <b>Dismiss</b> ends a Pending candidate
/// and creates nothing (no Action, no Task, no job).</para>
/// <para>Logs carry the candidate id, the outcome and a code, never a fact or an Action detail (ADR-015).</para>
/// </remarks>
internal sealed class CandidateDispositions
{
    private readonly ICandidateStore _store;
    private readonly ICandidateAccess _access;
    private readonly ICandidateActionRecorder _recorder;
    private readonly TimeProvider _time;
    private readonly ILogger<CandidateDispositions> _logger;

    public CandidateDispositions(
        ICandidateStore store, ICandidateAccess access, ICandidateActionRecorder recorder, TimeProvider time, ILogger<CandidateDispositions> logger)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _access = access ?? throw new ArgumentNullException(nameof(access));
        _recorder = recorder ?? throw new ArgumentNullException(nameof(recorder));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>The candidate, or null when it does not exist or the caller cannot read its right.</summary>
    internal async Task<DocketCandidate?> GetAsync(Guid candidateId, ClaimsPrincipal caller, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caller);
        try
        {
            return await ReadAsync(candidateId, caller, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A read that cannot be decided shows nothing (the store, the access check or the resolver behind it faulted). Type only (ADR-015).
            _logger.LogWarning("[RULES-CANDIDATE] candidate {CandidateId}: the read faulted ({ExceptionType}); nothing is shown.", candidateId, ex.GetType().Name);
            return null;
        }
    }

    /// <summary>
    /// Confirms the candidate: records its Action once and enqueues the evaluation of its plan. <paramref name="knownActionEventIds"/> names the Actions already
    /// there, when the person records a further one (<see cref="CandidateConfirmRequest"/>).
    /// </summary>
    internal Task<DispositionResult> ConfirmAsync(
        Guid candidateId, int checkedVersion, ClaimsPrincipal caller, Guid callerUserId, string correlationId, CancellationToken ct,
        IReadOnlyList<Guid>? knownActionEventIds = null) =>
        callerUserId == Guid.Empty
            ? NoPerson()
            : RunAsync(candidateId, caller, ct, async candidate =>
            {
                if ((ChangedSinceChecked(candidate, checkedVersion) ?? await NotPermittedAsync(candidate, caller, ct).ConfigureAwait(false)
                        ?? await RightClosedAsync(candidate, ct).ConfigureAwait(false) ?? DateOnRight(candidate, candidate)) is { } refused)
                    return refused;
                var (exists, known) = await KnownActionsAsync(candidate, candidate, knownActionEventIds, caller, ct).ConfigureAwait(false);
                return exists ?? await ConfirmCoreAsync(candidate, callerUserId, correlationId, CandidateState.Confirmed, known, ct).ConfigureAwait(false);
            });

    /// <summary>
    /// Finishes a confirmation that is already stored (task 500b): records the Action and keeps its id, as the confirm would have. It confirms nothing: a
    /// candidate that is not "finishing", or whose confirmation names no person, is refused and nothing is written. The caller's checks were made when the person
    /// confirmed; none is made here.
    /// </summary>
    internal async Task<DispositionResult> FinishAsync(DocketCandidate candidate, string correlationId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        if (!candidate.IsFinishing || candidate.DispositionedBy is not { } person || person == Guid.Empty)
            return new DispositionResult(DispositionOutcome.Refused, candidate, GateCodes.CandidateInvalid);
        return await GuardedAsync(candidate.Id, () => RecordAndKeepAsync(candidate, candidate, correlationId, ct)).ConfigureAwait(false);
    }

    /// <summary>Corrects the candidate (the original stays beside the correction) and confirms the corrected Action.</summary>
    internal Task<DispositionResult> CorrectAsync(
        Guid candidateId, int checkedVersion, CandidateCorrectionRequest correction, ClaimsPrincipal caller, Guid callerUserId, string correlationId,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(correction);
        if (callerUserId == Guid.Empty)
            return NoPerson();
        return RunAsync(candidateId, caller, ct, async candidate =>
        {
            if (candidate.State == CandidateState.Dismissed)
                return new DispositionResult(DispositionOutcome.Refused, candidate, GateCodes.Dismissed);
            if (await NotPermittedAsync(candidate, caller, ct).ConfigureAwait(false) is { } notPermitted)
                return notPermitted;
            if (candidate.State == CandidateState.Corrected)
            {
                // A retry of a correct whose recording did not finish (or that already finished): resume it, or answer the one Action. The
                // stored correction stands: values of this call that differ from it are not applied, and the answer says so.
                var resumed = ChangedSinceChecked(candidate, checkedVersion) ?? await RightClosedAsync(candidate, ct).ConfigureAwait(false) ?? await ConfirmCoreAsync(candidate, callerUserId, correlationId, CandidateState.Corrected, null, ct).ConfigureAwait(false);
                return resumed with { EarlierCorrectionStands = !Holds(candidate, correction) };
            }
            if (candidate.IsTerminal)
                return new DispositionResult(DispositionOutcome.Refused, candidate, GateCodes.AlreadyConfirmed);
            if ((ChangedSinceChecked(candidate, checkedVersion) ?? await RightClosedAsync(candidate, ct).ConfigureAwait(false)) is { } changed)
                return changed;
            if (!CorrectionIsValid(correction))
                return new DispositionResult(DispositionOutcome.Refused, candidate, GateCodes.CorrectionInvalid);

            var corrected = Apply(candidate, correction, callerUserId);
            if (DateOnRight(candidate, corrected) is { } onRight)
                return onRight;
            if (!CandidatePayload.Fits(corrected))
                return new DispositionResult(DispositionOutcome.Refused, candidate, GateCodes.PayloadTooLarge);

            // A correction that moves the candidate onto the key of ANOTHER candidate would give one office action two candidates and, once both are
            // confirmed, two Actions. Refuse it: the person confirms the candidate that already holds the key.
            if (corrected.Key != candidate.Key)
            {
                var holder = await _store.FindByKeyAsync(corrected.Key, ct).ConfigureAwait(false);
                if (holder is not null && holder.Id != candidate.Id)
                    return new DispositionResult(DispositionOutcome.Refused, candidate, GateCodes.KeyHeld);
            }

            var (exists, known) = await KnownActionsAsync(candidate, corrected, correction.KnownActionEventIds, caller, ct).ConfigureAwait(false);
            if (exists is not null)
                return exists;

            var stored = await _store.ReplaceAsync(corrected, candidate.Version, ct).ConfigureAwait(false);
            if (stored.Outcome != CandidateStoreOutcome.Replaced || stored.Candidate is null)
                return new DispositionResult(DispositionOutcome.Conflict, candidate, GateCodes.Conflict);

            return await ConfirmCoreAsync(stored.Candidate, callerUserId, correlationId, CandidateState.Corrected, known, ct).ConfigureAwait(false);
        });
    }

    /// <summary>Moves a Pending candidate to another reviewer.</summary>
    internal Task<DispositionResult> ReassignAsync(Guid candidateId, int checkedVersion, Guid newOwnerId, ClaimsPrincipal caller, CancellationToken ct) =>
        RunAsync(candidateId, caller, ct, async candidate =>
        {
            if (candidate.State == CandidateState.Dismissed)
                return new DispositionResult(DispositionOutcome.Refused, candidate, GateCodes.Dismissed);
            if (candidate.IsTerminal)
                return new DispositionResult(DispositionOutcome.Refused, candidate, GateCodes.AlreadyConfirmed);
            if (candidate.OwnerId != newOwnerId && ChangedSinceChecked(candidate, checkedVersion) is { } changed)
                return changed;
            if (newOwnerId == Guid.Empty || !await _access.CanUserReadAsync(candidate.RightId, newOwnerId, ct).ConfigureAwait(false))
                return new DispositionResult(DispositionOutcome.Refused, candidate, GateCodes.AssigneeInvalid);
            if (candidate.OwnerId == newOwnerId)
                return new DispositionResult(DispositionOutcome.AlreadyDone, candidate);

            var stored = await _store.ReplaceAsync(candidate with { OwnerId = newOwnerId }, candidate.Version, ct).ConfigureAwait(false);
            return stored.Outcome == CandidateStoreOutcome.Replaced
                ? Log(new DispositionResult(DispositionOutcome.Applied, stored.Candidate), "reassigned")
                : new DispositionResult(DispositionOutcome.Conflict, candidate, GateCodes.Conflict);
        });

    /// <summary>Dismisses a Pending candidate. Nothing is created.</summary>
    internal Task<DispositionResult> DismissAsync(Guid candidateId, int checkedVersion, ClaimsPrincipal caller, Guid callerUserId, CancellationToken ct) =>
        callerUserId == Guid.Empty ? NoPerson() : RunAsync(candidateId, caller, ct, async candidate =>
        {
            if (candidate.State == CandidateState.Dismissed)
                return new DispositionResult(DispositionOutcome.AlreadyDone, candidate);
            if (candidate.IsTerminal)
                return new DispositionResult(DispositionOutcome.Refused, candidate, GateCodes.AlreadyConfirmed);
            if (ChangedSinceChecked(candidate, checkedVersion) is { } changed)
                return changed;

            var dismissed = candidate with
            {
                State = CandidateState.Dismissed,
                DispositionedBy = callerUserId,
                DispositionedAt = _time.GetUtcNow(),
                StopReason = null,
                StoppedConfirmation = null,
            };
            var stored = await _store.ReplaceAsync(dismissed, candidate.Version, ct).ConfigureAwait(false);
            return stored.Outcome == CandidateStoreOutcome.Replaced
                ? Log(new DispositionResult(DispositionOutcome.Applied, stored.Candidate), "dismissed")
                : new DispositionResult(DispositionOutcome.Conflict, candidate, GateCodes.Conflict);
        });

    private async Task<DispositionResult> ConfirmCoreAsync(
        DocketCandidate candidate, Guid callerUserId, string correlationId, CandidateState target, IReadOnlyList<Guid>? known, CancellationToken ct)
    {
        if (candidate.State == CandidateState.Dismissed)
            return new DispositionResult(DispositionOutcome.Refused, candidate, GateCodes.Dismissed);
        if (candidate.IsTerminal && candidate.ActionEventId is not null)
            return new DispositionResult(DispositionOutcome.AlreadyDone, candidate, ActionEventId: candidate.ActionEventId);

        // A candidate that carries a person's correction ends Corrected, whichever call confirms it (a correct whose recording was refused
        // and rolled back leaves the correction stored; a plain confirm of it is still a correction for the labelled-example export).
        if (candidate.Correction is not null)
            target = CandidateState.Corrected;

        // Step 1, the exactly-once gate: the conditional write that marks the candidate confirmed. Whoever wins it (and a dismissal that
        // lands first) decides; nothing is recorded before it, so a dismissed candidate never gets an Action.
        var marked = candidate;
        if (!candidate.IsTerminal || candidate.StopReason is not null)
        {
            // The Action of the entry before is not there, and this person has read that on the card: they ask for the next one. At the last entry nothing is
            // raised, so the recorder stops it again.
            var next = CandidateStop.AsksForNextEntry(candidate.StopReason) && candidate.ActionEntry < DocketCandidate.MaxActionEntries;
            var mark = candidate with
            {
                State = candidate.IsTerminal ? candidate.State : target,
                DispositionedBy = callerUserId,
                DispositionedAt = _time.GetUtcNow(),
                KnownActionEventIds = candidate.IsTerminal ? candidate.KnownActionEventIds : known,
                FinishTries = 0,
                StopReason = null,
                StoppedConfirmation = null,
                ActionEntry = next ? candidate.ActionEntry + 1 : candidate.ActionEntry,
                ActionBegun = next ? null : candidate.ActionBegun,
            };
            var stored = await _store.ReplaceAsync(mark, candidate.Version, ct).ConfigureAwait(false);
            if (stored.Outcome == CandidateStoreOutcome.Replaced && stored.Candidate is not null)
            {
                marked = stored.Candidate;
            }
            else
            {
                var current = await _store.FindAsync(candidate.Id, ct).ConfigureAwait(false);
                if (current is null || !current.IsTerminal)
                    return new DispositionResult(DispositionOutcome.Conflict, candidate, GateCodes.Conflict);
                if (current.State == CandidateState.Dismissed)
                    return new DispositionResult(DispositionOutcome.Refused, current, GateCodes.Dismissed);
                if (current.ActionEventId is not null)
                    return new DispositionResult(DispositionOutcome.AlreadyDone, current, ActionEventId: current.ActionEventId);

                marked = current; // another confirm marked it and has not finished: resume its recording (the claim keeps it once)
            }
        }

        return await RecordAndKeepAsync(candidate, marked, correlationId, ct).ConfigureAwait(false);
    }

    // Steps 2 and 3, for a confirmation that is stored: "marked". "candidate" is what a refusal is answered with.
    private async Task<DispositionResult> RecordAndKeepAsync(DocketCandidate candidate, DocketCandidate marked, string correlationId, CancellationToken ct)
    {
        // Step 2: record the Action and enqueue its evaluation. The recorder's claim is the candidate id, so a resume, a retry and a
        // concurrent confirm all get the one Action.
        var record = await _recorder.RecordAsync(marked, correlationId, ct).ConfigureAwait(false);
        marked = record.Stored ?? marked;
        switch (record.State)
        {
            case CandidateRecordState.Refused:
                // A permanent refusal means no Action exists: hand the candidate back to the queue (Pending, no disposition) so a person can
                // correct or dismiss it. Best effort: if the write loses a race, whoever won it decided.
                await _store.ReplaceAsync(
                    marked with { State = CandidateState.Pending, DispositionedBy = null, DispositionedAt = null, KnownActionEventIds = null, FinishTries = 0, StopReason = null },
                    marked.Version, ct).ConfigureAwait(false);
                return new DispositionResult(DispositionOutcome.Refused, candidate, record.Code ?? GateCodes.RecordRefused,
                    RightDateColumn: record.Code == GateCodes.DateOnRight ? RightDateColumnOf(marked) : null);
            case CandidateRecordState.Unavailable:
                return new DispositionResult(DispositionOutcome.Unavailable, marked, GateCodes.Unavailable);
            case CandidateRecordState.Stopped:
                return Log(record.Code switch
                {
                    CandidateStop.RightClosed => new DispositionResult(DispositionOutcome.Refused, marked, GateCodes.RightClosed),
                    CandidateStop.RightGone => new DispositionResult(DispositionOutcome.NotFound, marked, GateCodes.NotFound),
                    _ => new DispositionResult(DispositionOutcome.Conflict, marked, GateCodes.Conflict),
                }, $"stopped: {record.Code}");
        }

        if (record.ActionEventId is not { } actionId || actionId == Guid.Empty)
            return new DispositionResult(DispositionOutcome.Unavailable, marked, GateCodes.Unavailable);

        // Step 3: keep the Action's id on the candidate. Losing this write means another call finished it first.
        var kept = marked with { ActionEventId = actionId, ActionBegun = null, StopReason = null, StoppedConfirmation = null };
        var finished = await _store.ReplaceAsync(kept, marked.Version, ct).ConfigureAwait(false);
        if (finished.Outcome == CandidateStoreOutcome.Replaced)
            return Log(new DispositionResult(DispositionOutcome.Applied, finished.Candidate, ActionEventId: actionId), marked.State.ToString());

        var latest = await _store.FindAsync(marked.Id, ct).ConfigureAwait(false);
        return latest is { ActionEventId: not null }
            ? new DispositionResult(DispositionOutcome.AlreadyDone, latest, ActionEventId: latest.ActionEventId)
            : new DispositionResult(DispositionOutcome.Conflict, marked, GateCodes.Conflict);
    }

    // Before the first write of a confirm or a correct. A finished candidate is only answered.
    private async Task<DispositionResult?> NotPermittedAsync(DocketCandidate candidate, ClaimsPrincipal caller, CancellationToken ct) =>
        candidate.IsFinished || await _access.CanCallerRecordAsync(candidate.RightId, caller, ct).ConfigureAwait(false)
            ? null
            : Log(new DispositionResult(DispositionOutcome.Refused, candidate, GateCodes.NotPermitted), "refused: the caller may not record on its right");

    // Before the first write of a confirm or a correct, and after the caller's own checks: the answer says something about the right.
    private async Task<DispositionResult?> RightClosedAsync(DocketCandidate candidate, CancellationToken ct) =>
        candidate.IsFinished || await _recorder.RightRefusalAsync(candidate, ct).ConfigureAwait(false) is not { } code
            ? null
            : Log(new DispositionResult(code == GateCodes.NotFound ? DispositionOutcome.NotFound : DispositionOutcome.Refused, candidate, code), $"refused: {code}");

    // Asked for a waiting candidate only: the recorder asks it again of one that is confirmed. "next" is the candidate as it would be recorded.
    private DispositionResult? DateOnRight(DocketCandidate candidate, DocketCandidate next) =>
        candidate.State == CandidateState.Pending && RightDateColumnOf(next) is { } column
            ? Log(new DispositionResult(DispositionOutcome.Refused, candidate, GateCodes.DateOnRight, RightDateColumn: column), $"refused: {GateCodes.DateOnRight}")
            : null;

    private static string? RightDateColumnOf(DocketCandidate candidate) => IpCreatingActionBaseDate.RightDateColumnOf(candidate.Resolution.ActionTypeCode);

    // Asked for a waiting candidate only: one that is confirmed is finished as it was confirmed. The Actions of the type and date of "next" (the candidate as it
    // would be recorded) must be the ones the call names. Known: what the confirmation keeps.
    private async Task<(DispositionResult? Refusal, IReadOnlyList<Guid>? Known)> KnownActionsAsync(
        DocketCandidate candidate, DocketCandidate next, IReadOnlyList<Guid>? named, ClaimsPrincipal caller, CancellationToken ct)
    {
        if (candidate.State != CandidateState.Pending)
            return (null, null);

        var there = await _access.FindReadableActionsAsync(next.Key, caller, ct).ConfigureAwait(false);
        if (!there.ToHashSet().SetEquals(named ?? []))
        {
            // The log says as much as the answer: nothing about how many, or about what the caller cannot read.
            var refusal = new DispositionResult(DispositionOutcome.Refused, candidate, GateCodes.ActionExists, ActionEventIds: there);
            return (Log(refusal, $"refused: {GateCodes.ActionExists}"), null);
        }

        if (there.Count == 0)
            return (null, null);
        return CandidatePayload.Fits(next with { KnownActionEventIds = there })
            ? (null, there)
            : (new DispositionResult(DispositionOutcome.Refused, candidate, GateCodes.PayloadTooLarge), null);
    }

    // The person decided on one version, and the caller's checks were made on it: another version was neither seen nor checked. Asked where the call would decide
    // something: a waiting candidate, or a stopped confirmation, which the caller would take over.
    private static DispositionResult? ChangedSinceChecked(DocketCandidate candidate, int checkedVersion) =>
        (candidate.State == CandidateState.Pending || candidate is { IsFinishing: true, StopReason: not null }) && candidate.Version != checkedVersion
            ? new DispositionResult(DispositionOutcome.Conflict, candidate, GateCodes.Conflict)
            : null;

    // A disposition names the person who made it (the audit trail and the labelled example): an empty id is a caller bug, refused before any read.
    private static Task<DispositionResult> NoPerson() =>
        Task.FromResult(new DispositionResult(DispositionOutcome.Refused, null, GateCodes.CandidateInvalid));

    private async Task<DispositionResult> RunAsync(
        Guid candidateId, ClaimsPrincipal caller, CancellationToken ct, Func<DocketCandidate, Task<DispositionResult>> disposition)
    {
        ArgumentNullException.ThrowIfNull(caller);
        return await GuardedAsync(candidateId, async () =>
        {
            var candidate = await ReadAsync(candidateId, caller, ct).ConfigureAwait(false);
            return candidate is null
                ? new DispositionResult(DispositionOutcome.NotFound, null, GateCodes.NotFound)
                : await disposition(candidate).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    private async Task<DispositionResult> GuardedAsync(Guid candidateId, Func<Task<DispositionResult>> disposition)
    {
        try
        {
            return await disposition().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The type is logged, never the message (it can carry a fact or a column value). Nothing was applied twice: every write is conditional.
            _logger.LogWarning("[RULES-CANDIDATE] candidate {CandidateId}: a collaborator faulted ({ExceptionType}); nothing further was applied.", candidateId, ex.GetType().Name);
            return new DispositionResult(DispositionOutcome.Unavailable, null, GateCodes.Unavailable);
        }
    }

    private async Task<DocketCandidate?> ReadAsync(Guid candidateId, ClaimsPrincipal caller, CancellationToken ct)
    {
        if (candidateId == Guid.Empty)
            return null;
        var candidate = await _store.FindAsync(candidateId, ct).ConfigureAwait(false);
        return candidate is not null && await _access.CanCallerReadAsync(candidate.RightId, caller, ct).ConfigureAwait(false) ? candidate : null;
    }

    private static bool CorrectionIsValid(CandidateCorrectionRequest correction) =>
        (correction.ActionTypeCode is not null || correction.OfficeDate is not null || correction.Facts is not null)
        && (correction.ActionTypeCode is null || DocketCandidate.IsWellFormedCode(correction.ActionTypeCode))
        && (correction.Facts is null || correction.Facts.All(f =>
            !string.IsNullOrWhiteSpace(f.Name) && f.Value is not null
            && (f.Span is null || (DocketCandidate.IsWellFormedRef(f.Span.SourceRef) && f.Span.Start >= 0 && f.Span.Length >= 0))));

    /// <summary>Whether <paramref name="candidate"/> already has every value that <paramref name="correction"/> names.</summary>
    private static bool Holds(DocketCandidate candidate, CandidateCorrectionRequest correction) =>
        (correction.ActionTypeCode is not { } code || string.Equals(code, candidate.Resolution.ActionTypeCode, StringComparison.OrdinalIgnoreCase))
        && (correction.OfficeDate is not { } date || date == candidate.OfficeDate)
        && (correction.Facts is not { } facts || HoldsFacts(candidate.Facts, facts));

    // Each named fact takes one stored fact, so a fact named twice needs two. Those with a span choose first; one without a span takes any of its name and value.
    private static bool HoldsFacts(IReadOnlyList<ExtractedFact> stored, IReadOnlyList<ExtractedFact> named)
    {
        var left = stored.ToList();
        return named.Count == left.Count && named.OrderBy(f => f.Span is null).All(f =>
        {
            var at = left.FindIndex(s => f.Span is null ? s.Name == f.Name && s.Value == f.Value : s == f);
            if (at >= 0)
                left.RemoveAt(at);
            return at >= 0;
        });
    }

    private DocketCandidate Apply(DocketCandidate candidate, CandidateCorrectionRequest correction, Guid correctedBy)
    {
        // The original is the candidate as the channels produced it: the first correction's input. A retry keeps it.
        var original = candidate.Original
            ?? (candidate with { Plan = null, Original = null, Correction = null, StopReason = null, StoppedConfirmation = null, ActionEntry = 1, ActionBegun = null });
        var facts = correction.Facts?.Select(named => Grounded(named, candidate.Facts)).ToList();

        // The facts a correction set stay recorded when the same person corrects again without naming facts.
        var earlier = candidate.Correction is { } before && before.CorrectedBy == correctedBy ? before.Facts : null;
        return candidate with
        {
            Resolution = correction.ActionTypeCode is { } code ? candidate.Resolution with { ActionTypeCode = code } : candidate.Resolution,
            OfficeDate = correction.OfficeDate ?? candidate.OfficeDate,
            Facts = facts ?? candidate.Facts,
            Plan = null, // computed from the facts before the correction
            Original = original,
            Correction = new CandidateCorrection(correctedBy, _time.GetUtcNow(), correction.ActionTypeCode, correction.OfficeDate, facts ?? earlier),
        };
    }

    // A value a person types has no span of its own: it takes the span of the one fact of its name, when there is exactly one.
    private static ExtractedFact Grounded(ExtractedFact named, IReadOnlyList<ExtractedFact> current)
    {
        if (named.Span is not null)
            return named;

        var same = current.Where(f => string.Equals(f.Name, named.Name, StringComparison.Ordinal)).Take(2).ToList();
        return same.Count == 1 ? named with { Span = same[0].Span } : named;
    }

    private DispositionResult Log(DispositionResult result, string what)
    {
        _logger.LogInformation("[RULES-CANDIDATE] candidate {CandidateId} {What}.", result.Candidate?.Id, what);
        return result;
    }
}
