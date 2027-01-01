using System.Globalization;
using System.Text.Json;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Spaarke.Rules.Evaluation;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip.Engine;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Rules.Catalog;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Evaluation.Ip;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;

namespace Sprk.Bff.Api.Services.Rules.Execution.Intake;

/// <summary>Whether a right takes an Action, read as the application.</summary>
internal enum CandidateRightState
{
    Open,

    /// <summary>Inactive, or its lifecycle is Closed.</summary>
    Closed,

    Gone,
}

/// <summary>
/// Records the one Action of a confirmed docket candidate and enqueues its evaluation (spaarke-rules-engine-r1 task 500b;
/// <see cref="ICandidateActionRecorder"/> is the contract).
/// </summary>
/// <remarks>
/// <para><b>The Action.</b> One <c>sprk_event</c> through the one server create, as the system for the person who confirmed: they are its creator person. Origin
/// System, filed under the right (its only parent, so the right gives it its owner and its access), the Action type and the base date. No rule stamp and no seal:
/// a person made it, not a rule. Nothing else of the candidate is on it.</para>
/// <para><b>Once.</b> Its id is derived from the candidate's id and the number of the entry (<see cref="CreateOnlyRecordId.ForCandidateAction"/>, sent create-only) and its
/// claim is <see cref="ClaimOf"/>, the same for every entry, so at most one row can hold it. A row is the candidate's Action only when it has one of those ids, this application created it on nobody's behalf, its origin is System and
/// it is about the same right. The claim alone does not count.
/// Any other row at the id or the claim is logged as an error by its id, and the candidate is refused (<see cref="GateCodes.ActionIdHeld"/>).</para>
/// <para><b>Entries.</b> Only the entry the confirmation names is created (<see cref="DocketCandidate.ActionEntry"/>); a person's decision raises it, nothing here does. A
/// row that is there counts whatever its number, and before any mark; a closed or inactive Action is there.</para>
/// <para><b>An Action that is not there any more.</b> That the create begins is stored before it, on the version read (<see cref="DocketCandidate.ActionBegun"/>); when that
/// write fails or its end is not known, nothing is created. A refused create takes it back; a fault does not. So a later call that finds no row knows: a trusted mark
/// "deleted by a person" sends the candidate back to waiting (<see cref="CandidateStop.ActionDeleted"/>). A begun create without a row and without a mark is left alone for
/// <see cref="BegunGrace"/>, then stopped (<see cref="CandidateStop.ActionNotFound"/>), and sent back to waiting after <see cref="NotFoundFor"/>. "No row" is a read by id that
/// says not found, and no row with the claim. An answer of Dataverse that it refused the create (4xx) is no fault: it created nothing. Anything not known changes nothing. All of it happens under the lease, each write on the version read.</para>
/// <para><b>The right, last.</b> Its state is read again directly before the create: with a closed one the candidate waits again (<see cref="CandidateStop.RightClosed"/>), so
/// it can be dismissed; a missing one stops the confirmation; an unreadable one creates nothing.</para>
/// <para><b>A date of the right.</b> A type whose base date is one of the right's own dates (<see cref="IpCreatingActionBaseDate"/>) is entered on the right, so no
/// Action of it is created here (<see cref="GateCodes.DateOnRight"/>).</para>
/// <para><b>The lease.</b> <see cref="CandidateRightLease"/> of the right is held from the look for that row to the create; under it the candidate is read again,
/// and must still be the confirmation asked for. It is the only lease this class takes. The engine's lease per right is the evaluation job's, later and in
/// another call, so the order "candidate lease first" holds and neither waits for the other.</para>
/// <para><b>An interrupted call.</b> The evaluation is enqueued after the create, also for an Action that was already there. So a call that ended between the two
/// is completed by the next one, and <c>rules.evaluate</c> runs once per Action and release whatever the number of messages.</para>
/// <para><b>Who may.</b> The person was asked before the confirmation was stored (<see cref="CandidateDispositions"/>). This class reads the confirmation from the
/// payload and records none that names no person. Logs carry ids and codes only (ADR-015).</para>
/// </remarks>
internal sealed class CandidateActionRecorder : ICandidateActionRecorder
{
    /// <summary>What the claim of every recorded Action starts with.</summary>
    internal const string ClaimPrefix = RulesEventColumns.CandidateActionKeyPrefix;

    /// <summary>How long a begun create without a row may still be under way.</summary>
    internal static readonly TimeSpan BegunGrace = TimeSpan.FromMinutes(5);

    /// <summary>How long after it began a create without a row can still be finished by a late row; after that the candidate waits again.</summary>
    internal static readonly TimeSpan NotFoundFor = TimeSpan.FromHours(24);

    private const string StateColumn = "statecode";
    private const string ModifiedOnColumn = "modifiedon";

    private static readonly string[] HolderColumns =
    [
        RunRecorder.CreatedByColumn, RunRecorder.CreatedOnBehalfByColumn, EngineEventColumns.Source, EngineEventRegardingLock.RightColumn, EngineEventColumns.IntentKey,
    ];

    private readonly RecordCreationService _records;
    private readonly IGenericEntityService _dataverse;
    private readonly ICandidateStore _store;
    private readonly RunRecorder _runs;
    private readonly JobSubmissionService _jobs;
    private readonly IScheduledJobLease _lease;
    private readonly TimeProvider _time;
    private readonly ILogger<CandidateActionRecorder> _logger;

    public CandidateActionRecorder(
        RecordCreationService records, IGenericEntityService dataverse, ICandidateStore store, RunRecorder runs, JobSubmissionService jobs,
        IScheduledJobLease lease, TimeProvider time, ILogger<CandidateActionRecorder> logger)
    {
        _records = records ?? throw new ArgumentNullException(nameof(records));
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _runs = runs ?? throw new ArgumentNullException(nameof(runs));
        _jobs = jobs ?? throw new ArgumentNullException(nameof(jobs));
        _lease = lease ?? throw new ArgumentNullException(nameof(lease));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>The claim key of every Action of candidate <paramref name="candidateId"/>.</summary>
    internal static string ClaimOf(Guid candidateId) => $"{ClaimPrefix}{candidateId:N}";

    /// <summary>The id of the Action of candidate <paramref name="candidateId"/> with the number <paramref name="entry"/>.</summary>
    internal static Guid ActionIdOf(Guid candidateId, int entry) => CreateOnlyRecordId.ForCandidateAction(candidateId, entry).Value;

    /// <summary>Every id an Action of candidate <paramref name="candidateId"/> can have, by its number.</summary>
    internal static Guid[] ActionIdsOf(Guid candidateId) =>
        [.. Enumerable.Range(1, DocketCandidate.MaxActionEntries).Select(entry => ActionIdOf(candidateId, entry))];

    /// <summary>The candidate <paramref name="claim"/> names; null when it is not written exactly as <see cref="ClaimOf"/> writes one.</summary>
    internal static Guid? CandidateOfClaim(string? claim) =>
        claim is not null && claim.StartsWith(ClaimPrefix, StringComparison.Ordinal) && Guid.TryParseExact(claim.AsSpan(ClaimPrefix.Length), "N", out var candidate)
        && candidate != Guid.Empty && string.Equals(ClaimOf(candidate), claim, StringComparison.Ordinal)
            ? candidate
            : null;

    /// <inheritdoc />
    public async Task<CandidateRecordResult> RecordAsync(DocketCandidate candidate, string correlationId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentException.ThrowIfNullOrWhiteSpace(correlationId);
        try
        {
            var result = await RecordOnceAsync(candidate, ct).ConfigureAwait(false);
            if (result is not { State: CandidateRecordState.Recorded or CandidateRecordState.AlreadyRecorded, ActionEventId: { } actionId })
                return result;

            if (!await KeepChoiceAsync(candidate, result.Stored, actionId, ct).ConfigureAwait(false))
                return Unavailable with { Stored = result.Stored };

            await _jobs.SubmitJobAsync(EvaluateActionJobHandler.CreateJob(new EvaluateActionPayload(actionId, candidate.RightId), correlationId), ct)
                .ConfigureAwait(false);
            _logger.LogInformation("[RULES-INTAKE] candidate {CandidateId}: Action {EventId} {State}; its evaluation is enqueued.", candidate.Id, actionId, result.State);
            return result;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-INTAKE] candidate {CandidateId}: recording its Action did not end ({ExceptionType}); the next call goes on.",
                candidate.Id, ex.GetType().Name);
            return Unavailable;
        }
    }

    /// <inheritdoc />
    public async Task<string?> RightRefusalAsync(DocketCandidate candidate, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        var (state, _) = await ReadRightAsync(candidate.RightId, ct).ConfigureAwait(false);
        if (state == CandidateRightState.Open || (candidate.IsFinishing && await HasHolderAsync(candidate.Id, ct).ConfigureAwait(false)))
            return null;
        return state == CandidateRightState.Closed ? GateCodes.RightClosed : GateCodes.NotFound;
    }

    /// <inheritdoc />
    public async Task<string?> ChoiceRefusalAsync(DocketCandidate next, Guid person, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(next);
        if (await HasHolderAsync(next.Id, ct).ConfigureAwait(false))
        {
            // The confirmation before left something out too, so its choice row comes before every evaluation: the Action waits for it, or the row is there and stands.
            return next.TaskChoice is { NotTrusted: false } ? null : GateCodes.ChoiceTooLate;
        }

        var type = await EngineEventCreator.ResolveEventTypeAsync(_dataverse, next.Resolution.ActionTypeCode, _logger, ct).ConfigureAwait(false);
        if (type.Code == EngineEventCreator.EventTypeReadFailedCode)
            return GateCodes.ChoiceUnavailable;

        var refusal = await _records.DecideOnlyAsync(RequestFor(next, ActionTypeIdOf(type)), PrincipalOf(person), ct).ConfigureAwait(false);
        if (refusal is null)
            return null;
        _logger.LogWarning("[RULES-INTAKE] candidate {CandidateId}: its Action would not be created: {Kind} {Code}; the choice was not taken.", next.Id, refusal.Kind, refusal.Code);
        return CandidateEventCreator.NoOwner(refusal) ? GateCodes.ChoiceOwnerNotDecided : GateCodes.ChoiceUnavailable;
    }

    /// <summary>
    /// Makes the choice row of the Action from what the person left out with the confirmation (task 408b-2). False: it is not known to be kept, and the Action is not evaluated yet; the
    /// next call goes on. True: nothing was left out, the row is there, or the choice cannot be used and that is on the administrators' list, by ids and a code.
    /// A stored candidate that is gone, or that the check refuses, no longer says what was decided: a choice the caller still has is then one that cannot be used.
    /// With a reason the row is read back too, because the caller then lets go of the text. A candidate whose text is gone already is only compared with the row, never stored from.
    /// </summary>
    /// <param name="candidate">The candidate as the caller has it.</param>
    /// <param name="stored">It as this call has stored it; null when it only found the Action, and then the stored one is read: only that says what was decided.</param>
    /// <param name="actionId">The Action.</param>
    /// <param name="ct">The cancellation token.</param>
    private async Task<bool> KeepChoiceAsync(DocketCandidate candidate, DocketCandidate? stored, Guid actionId, CancellationToken ct)
    {
        var now = stored ?? await _store.FindAsync(candidate.Id, ct).ConfigureAwait(false);
        if ((now ?? candidate).TaskChoice is not { } choice)
            return true;

        string? notUsed;
        if (now is null || !choice.IsOf(now) || actionId != ActionIdOf(now.Id, now.ActionEntry))
        {
            switch (await _runs.DropTaskChoiceAsync(actionId, candidate.RightId, ct).ConfigureAwait(false))
            {
                case TaskChoiceDropOutcome.Unavailable:
                    return false;
                case TaskChoiceDropOutcome.HasRun:
                    notUsed = TaskChoiceNotUsed.OtherChoice;
                    break;
                default:
                    notUsed = TaskChoiceNotUsed.NotTrusted;
                    break;
            }
        }
        else if (choice.Tasks.Count == 0)
        {
            // The person left out nothing and took over a confirmation that had: its row may be there, and does not count any more.
            var dropped = await _runs.DropTaskChoiceAsync(actionId, now.RightId, ct).ConfigureAwait(false);
            if (dropped == TaskChoiceDropOutcome.Unavailable)
                return false;
            notUsed = dropped == TaskChoiceDropOutcome.HasRun ? TaskChoiceNotUsed.OtherChoice : null;
        }
        else
        {
            var type = now.Resolution.ActionTypeCode;
            var kept = choice.Tasks.Any(task => task is { HasReason: true, Reason: null })
                ? TaskChoiceWriteOutcome.AlreadyStored
                : await _runs.RecordTaskChoiceOfActionAsync(actionId, now.RightId, type, choice.ChosenBy, EntriesOf(now, choice), ct).ConfigureAwait(false);
            if (kept is TaskChoiceWriteOutcome.Stored or TaskChoiceWriteOutcome.AlreadyStored && choice.Tasks.Any(task => task.HasReason))
            {
                kept = await _runs.CheckStoredTaskChoiceAsync(
                    actionId, now.RightId, type, choice.ChosenBy, [.. EntriesOf(now, choice).Zip(choice.Tasks, (entry, task) => (entry, task.HasReason))], ct).ConfigureAwait(false);
            }

            switch (kept)
            {
                case TaskChoiceWriteOutcome.Stored or TaskChoiceWriteOutcome.AlreadyStored:
                    return true;
                case TaskChoiceWriteOutcome.ExistsWithOtherContent:
                    notUsed = TaskChoiceNotUsed.OtherChoice;
                    break;
                case TaskChoiceWriteOutcome.NotTrusted:
                    notUsed = TaskChoiceNotUsed.NotTrusted;
                    break;
                default:
                    _logger.LogWarning("[RULES-INTAKE] candidate {CandidateId}: the choice of Action {EventId} is not kept ({Outcome}); it is not evaluated yet.", now.Id, actionId, kept);
                    return false;
            }
        }

        if (notUsed is null)
            return true;

        // Before the evaluation is enqueued: a fault here is thrown, and the next call comes here again.
        _logger.LogError("[RULES-INTAKE] candidate {CandidateId}: the choice of the confirmation of Action {EventId} is not used ({Reason}); a person has to check its Tasks.", candidate.Id, actionId, notUsed);

        // Without an entry that can be used: a candidate or an entry that is there and refused makes the list say that it is not complete (CandidateCases).
        if (!await _runs.ChangeCandidateAsync(candidate.Id, entry => entry with { ChoiceNotUsed = notUsed }, ct).ConfigureAwait(false))
            _logger.LogError("[RULES-INTAKE] candidate {CandidateId} has no register entry that can be used; the choice that is not used is not on the list.", candidate.Id);
        return true;
    }

    private static List<TaskChoiceEntry> EntriesOf(DocketCandidate candidate, CandidateTaskChoice choice) => [.. choice.Tasks.Select(task => new TaskChoiceEntry
    {
        RuleKey = task.RuleKey,
        RuleVersion = task.RuleVersion,
        BlockId = task.BlockId,
        MemberKey = task.MemberKey,
        RightId = candidate.RightId.ToString("D", CultureInfo.InvariantCulture),
        SeenDueDate = LocalDate.FromDateOnly(task.SeenDueDate),
        Reason = task.Reason,
    })];

    private static Guid? ActionTypeIdOf(EventTypeResolution type) => type.Kind == (int)EventTypeCatalogKind.Action ? type.Id : null;

    private static RecordCreationPrincipal PrincipalOf(Guid person) => RecordCreationPrincipal.ForSystem(RecordRequester.Of(systemUserId: person));

    /// <summary>The state of a right and its last change, read as the application now. A right whose state was not read is a fault, never open or closed.</summary>
    internal async Task<(CandidateRightState State, DateTime? ModifiedOn)> ReadRightAsync(Guid rightId, CancellationToken ct)
    {
        var query = new QueryExpression(IpNumbering.RightTable)
        {
            ColumnSet = new ColumnSet(StateColumn, IpStatus.LifecycleColumn, ModifiedOnColumn),
            TopCount = 1,
        };
        query.Criteria.AddCondition(IpNumbering.RightTable + "id", ConditionOperator.Equal, rightId);
        if ((await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities.FirstOrDefault() is not { } right)
            return (CandidateRightState.Gone, null);
        if (right.GetAttributeValue<OptionSetValue>(StateColumn)?.Value is not { } active)
            throw new CandidateUnavailableException("The right was read without its state.");
        return (active != 0 || right.GetAttributeValue<OptionSetValue>(IpStatus.LifecycleColumn)?.Value == IpStatus.ClosedLifecycle
            ? CandidateRightState.Closed
            : CandidateRightState.Open, right.GetAttributeValue<DateTime?>(ModifiedOnColumn));
    }

    /// <summary>Whether a read by id says that the event <paramref name="id"/> does not exist. Any other failure is thrown.</summary>
    internal static async Task<bool> IsGoneAsync(IGenericEntityService dataverse, Guid id, CancellationToken ct)
    {
        try
        {
            await dataverse.RetrieveAsync(EngineEventColumns.Table, id, [EngineEventColumns.Table + "id"], ct).ConfigureAwait(false);
            return false;
        }
        catch (Exception ex) when (RecordContainerResolver.IsRecordNotFoundInChain(ex))
        {
            return true;
        }
    }

    /// <summary>Whether a row holds one of the ids or the claim of the Action of <paramref name="candidateId"/>, whoever made it.</summary>
    internal async Task<bool> HasHolderAsync(Guid candidateId, CancellationToken ct) =>
        (await HoldersAsync(candidateId, ct).ConfigureAwait(false)).Count > 0;

    private static CandidateRecordResult Unavailable => new(CandidateRecordState.Unavailable, null, GateCodes.Unavailable);

    private async Task<CandidateRecordResult> RecordOnceAsync(DocketCandidate candidate, CancellationToken ct)
    {
        await using var lease = await CandidateRightLease.TakeAsync(_lease, candidate.RightId, _logger, ct).ConfigureAwait(false);
        if (await JudgeHoldersAsync(candidate, ct).ConfigureAwait(false) is { } held)
            return held;

        var now = await _store.FindAsync(candidate.Id, ct).ConfigureAwait(false);
        if (now is null || now.Version != candidate.Version || !now.IsFinishing || now.DispositionedBy is not { } person || person == Guid.Empty)
        {
            _logger.LogInformation("[RULES-INTAKE] candidate {CandidateId}: it is not the confirmation it was; nothing recorded.", candidate.Id);
            return Unavailable;
        }

        if (await JudgeEarlierCreateAsync(now, person, lease, ct).ConfigureAwait(false) is { } earlier)
            return earlier;

        if (IpCreatingActionBaseDate.RightDateColumnOf(now.Resolution.ActionTypeCode) is not null)
        {
            _logger.LogInformation("[RULES-INTAKE] candidate {CandidateId}: its date is entered on the right itself ({Code}); nothing recorded.", candidate.Id, GateCodes.DateOnRight);
            return new CandidateRecordResult(CandidateRecordState.Refused, null, GateCodes.DateOnRight);
        }

        var type = await EngineEventCreator.ResolveEventTypeAsync(_dataverse, now.Resolution.ActionTypeCode, _logger, ct).ConfigureAwait(false);
        if (type.Code == EngineEventCreator.EventTypeReadFailedCode)
            return Unavailable;

        var request = RequestFor(now, ActionTypeIdOf(type));
        var (right, _) = await ReadRightAsync(now.RightId, ct).ConfigureAwait(false);
        if (right == CandidateRightState.Gone)
            return await StopAsync(now, CandidateStop.RightGone, lease, ct).ConfigureAwait(false);
        if (right != CandidateRightState.Open)
            return await StoreStopAsync(now, Waiting(now, person, CandidateStop.RightClosed), CandidateStop.RightClosed, lease, ct).ConfigureAwait(false);

        // From here to the end of the create the caller's own cancellation does not count: a closed browser would leave a create nobody knows the end of.
        await lease.ConfirmAsync(ct).ConfigureAwait(false);
        var begun = await _store.ReplaceAsync(now with { ActionBegun = _time.GetUtcNow() }, now.Version, CancellationToken.None).ConfigureAwait(false);
        if (begun is not { Outcome: CandidateStoreOutcome.Replaced, Candidate: { } started })
        {
            _logger.LogInformation("[RULES-INTAKE] candidate {CandidateId}: it changed before its Action was created; nothing recorded.", candidate.Id);
            return Unavailable;
        }

        RecordCreationOutcome outcome;
        try
        {
            outcome = await _records.CreateAsync(request, PrincipalOf(person), CancellationToken.None).ConfigureAwait(false);
        }
        catch (HttpRequestException ex) when (ex.StatusCode is { } status && (int)status is >= 400 and < 500 && status != System.Net.HttpStatusCode.RequestTimeout)
        {
            _logger.LogWarning("[RULES-INTAKE] candidate {CandidateId}: Dataverse refused the create of its Action ({Status}).", candidate.Id, (int)status);
            return Unavailable with { Stored = await TakeBackAsync(started).ConfigureAwait(false) };
        }

        if (outcome.CreatedId is { } created)
            return new CandidateRecordResult(CandidateRecordState.Recorded, created, Stored: started);

        _logger.LogWarning("[RULES-INTAKE] candidate {CandidateId}: its Action was not created: {Kind} {Code}.", candidate.Id, outcome.Refusal?.Kind, outcome.Refusal?.Code);
        // An owner or a setting an administrator can put right does not make the confirmation final: it is tried again.
        var answer = Unavailable;
        if (outcome.Refusal?.Code is RecordCreationService.RecordIdTakenCode or RecordCreationService.EngineClaimHeldCode)
        {
            // A row had the id or the claim. When it is not there any more, it may have been this Action, deleted since: "begun" stays.
            if (await JudgeHoldersAsync(candidate, CancellationToken.None).ConfigureAwait(false) is not { } taken)
                return Unavailable with { Stored = started };
            if (taken.State != CandidateRecordState.Refused)
                return taken with { Stored = started };
            answer = taken;
        }
        else if (outcome.Refusal is null)
        {
            return Unavailable with { Stored = started };
        }

        return answer with { Stored = await TakeBackAsync(started).ConfigureAwait(false) };
    }

    /// <summary>The create was refused, so this call created nothing: takes "begun" back. When that write does not get through, "begun" stays.</summary>
    private async Task<DocketCandidate> TakeBackAsync(DocketCandidate started) =>
        await _store.ReplaceAsync(started with { ActionBegun = null }, started.Version, CancellationToken.None).ConfigureAwait(false)
            is { Outcome: CandidateStoreOutcome.Replaced, Candidate: { } again }
            ? again
            : started;

    /// <summary>
    /// What an earlier create of the entry <paramref name="now"/> names came to, when no row holds one of the ids or the claim: null when there was none, so it may be
    /// created now.
    /// </summary>
    private async Task<CandidateRecordResult?> JudgeEarlierCreateAsync(DocketCandidate now, Guid person, CandidateRightLease lease, CancellationToken ct)
    {
        // Only this entry's mark: a person has decided again after each one before it.
        var id = ActionIdOf(now.Id, now.ActionEntry);
        var mark = (await RunRecorder.ReadDeletedActionsAsync(_dataverse, [id], ct).ConfigureAwait(false))[id];
        if (mark.State == ActionDeletedState.CannotTell)
        {
            _logger.LogWarning("[RULES-INTAKE] candidate {CandidateId}: whether its Action was deleted is not known ({Reason}); nothing recorded.", now.Id, mark.Reason);
            return Unavailable;
        }

        if (mark.State != ActionDeletedState.Found && now.ActionBegun is null)
            return null;
        if (!await IsGoneAsync(_dataverse, id, ct).ConfigureAwait(false))
            return Unavailable;
        if (mark.State == ActionDeletedState.Found)
            return await StoreStopAsync(now, Waiting(now, person, CandidateStop.ActionDeleted), CandidateStop.ActionDeleted, lease, ct).ConfigureAwait(false);

        var since = _time.GetUtcNow() - now.ActionBegun!.Value;
        if (since < BegunGrace)
        {
            _logger.LogInformation("[RULES-INTAKE] candidate {CandidateId}: the create of its Action began a moment ago; nothing recorded.", now.Id);
            return Unavailable;
        }

        return since < NotFoundFor
            ? await StopAsync(now, CandidateStop.ActionNotFound, lease, ct).ConfigureAwait(false)
            : await StoreStopAsync(now, Waiting(now, person, CandidateStop.ActionNotFound), CandidateStop.ActionNotFound, lease, ct).ConfigureAwait(false);
    }

    /// <summary>Stops the confirmation, which stands. One that is stopped for the same reason already is not written again.</summary>
    private async Task<CandidateRecordResult> StopAsync(DocketCandidate now, string reason, CandidateRightLease lease, CancellationToken ct)
    {
        if (now.StopReason == reason)
            return new CandidateRecordResult(CandidateRecordState.Stopped, null, reason, now);
        return await StoreStopAsync(now, StoppedFor(now, reason), reason, lease, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// The candidate <paramref name="now"/> with its confirmation stopped. When the right is gone its Action can never be recorded, so the text of a reason goes with this write. Any other stop is
    /// no end: the confirmation stands until a person decides again, which replaces its choice, and the text stays till then.
    /// </summary>
    internal static DocketCandidate StoppedFor(DocketCandidate now, string reason) => now with
    {
        FinishTries = CandidateResumer.Stop,
        StopReason = reason,
        TaskChoice = reason == CandidateStop.RightGone ? now.TaskChoice?.WithoutReasons() : now.TaskChoice,
    };

    /// <summary>
    /// The candidate <paramref name="now"/> when the confirmation of <paramref name="person"/> has ended without an Action: it waits again, with the reason and whose
    /// confirmation it was.
    /// </summary>
    internal static DocketCandidate Waiting(DocketCandidate now, Guid person, string reason) => now with
    {
        State = CandidateState.Pending,
        DispositionedBy = null,
        DispositionedAt = null,
        KnownActionEventIds = null,
        TaskChoice = null,
        FinishTries = 0,
        StopReason = reason,
        StoppedConfirmation = new StoppedConfirmation(person, now.DispositionedAt ?? DateTimeOffset.UnixEpoch),
    };

    private async Task<CandidateRecordResult> StoreStopAsync(DocketCandidate now, DocketCandidate next, string reason, CandidateRightLease lease, CancellationToken ct)
    {
        await lease.ConfirmAsync(ct).ConfigureAwait(false);
        if (await _store.ReplaceAsync(next, now.Version, ct).ConfigureAwait(false) is not { Outcome: CandidateStoreOutcome.Replaced, Candidate: { } stored })
            return Unavailable;

        _logger.LogError(
            "[RULES-INTAKE] candidate {CandidateId} of right {RightId}: the confirmation of {PersonId} at {ConfirmedAt:O} has no Action (entry {Entry}) and is not tried again ({Reason}); a person has to decide again.",
            now.Id, now.RightId, now.DispositionedBy, now.DispositionedAt, now.ActionEntry, reason);
        return new CandidateRecordResult(CandidateRecordState.Stopped, null, reason, stored);
    }

    /// <summary>The create of <paramref name="candidate"/>'s Action.</summary>
    private static RecordCreationRequest RequestFor(DocketCandidate candidate, Guid? eventTypeId)
    {
        var id = CreateOnlyRecordId.ForCandidateAction(candidate.Id, candidate.ActionEntry);
        var body = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            [CreateTaskHandler.NameColumn] = candidate.Resolution.ActionTypeCode,
            [EngineEventRegardingLock.TypeCodeColumn] = candidate.Resolution.ActionTypeCode,
            [EngineEventColumns.BaseDate] = CreateTaskHandler.DateText(LocalDate.FromDateOnly(candidate.OfficeDate)),
            [EngineEventColumns.Source] = EngineEventRegardingLock.SystemSourceValue,
            [CandidateEventCreator.RegardingRightBind] = $"/{IpCreatingActionRaiser.RightEntitySet}({candidate.RightId:D})",
            [EngineEventColumns.IntentKey] = ClaimOf(candidate.Id),
        };
        List<DataverseWriteItemMapper.MappedLookup> lookups =
            [new(EngineEventRegardingLock.RightColumn, IpNumbering.RightTable, IpCreatingActionRaiser.RightEntitySet, candidate.RightId)];
        if (eventTypeId is { } typeId)
        {
            body[EngineEventCreator.EventTypeBind] = $"/{EventTypeRef.EntitySet}({typeId:D})";
            lookups.Add(new(EngineEventRegardingLock.TypeLookupColumn, EventTypeColumns.Table, EventTypeRef.EntitySet, typeId));
        }

        return new RecordCreationRequest(
            EngineEventColumns.Table,
            new RecordCreationPayload.Mapped(new DataverseWriteItemMapper.MappedItem(
                JsonSerializer.Serialize(body), [.. body.Keys.Select(k => SecureRootInheritance.NormalizeColumn(k).Trim())])
            {
                Lookups = [.. lookups],
            }))
        {
            CorrelationId = id.Value.ToString("N"),
            EngineRoute = new EngineRunRoute(EngineRunKind.Intake, candidate.Id), // it may write the claim column
            CreateOnlyId = id,
            Grantor = AssignedAccessGrantor.None,
        };
    }

    /// <summary>The answer of the rows that hold one of the Action's ids or its claim: recorded, or refused; null when there is none.</summary>
    private async Task<CandidateRecordResult?> JudgeHoldersAsync(DocketCandidate candidate, CancellationToken ct)
    {
        var holders = await HoldersAsync(candidate.Id, ct).ConfigureAwait(false);
        if (holders.Count == 0)
            return null;

        var app = await _dataverse.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        if (app == Guid.Empty)
            return Unavailable;

        // The claim's holder first: only one row can have it.
        var ids = ActionIdsOf(candidate.Id);
        var own = holders.Where(row => ids.Contains(row.Id) && IsActionOf(row, candidate.RightId, app))
            .OrderByDescending(row => CandidateRow.SameKey(row.GetAttributeValue<string>(EngineEventColumns.IntentKey) ?? "", ClaimOf(candidate.Id))).ThenByDescending(row => Array.IndexOf(ids, row.Id))
            .FirstOrDefault();
        if (own is null)
        {
            var holder = holders.FirstOrDefault(row => ids.Contains(row.Id)) ?? holders[0];
            _logger.LogError("[RULES-INTAKE] candidate {CandidateId}: row {EventId} holds the id or the claim of its Action and is not its Action ({Code}); nothing recorded.",
                candidate.Id, holder.Id, GateCodes.ActionIdHeld);
            return new CandidateRecordResult(CandidateRecordState.Refused, null, GateCodes.ActionIdHeld);
        }

        return new CandidateRecordResult(CandidateRecordState.AlreadyRecorded, own.Id);
    }

    /// <summary>
    /// Whether <paramref name="row"/>, which has a derived id, is an Action this class recorded about <paramref name="rightId"/>: created by this application
    /// (<paramref name="app"/>) on nobody's behalf, of origin System, about that right. Its creator person is the one who confirmed and decides nothing here.
    /// </summary>
    private static bool IsActionOf(Entity row, Guid rightId, Guid app) =>
        row.GetAttributeValue<EntityReference>(RunRecorder.CreatedByColumn)?.Id == app
        && row.GetAttributeValue<EntityReference>(RunRecorder.CreatedOnBehalfByColumn) is null
        && row.GetAttributeValue<OptionSetValue>(EngineEventColumns.Source)?.Value == EngineEventRegardingLock.SystemSourceValue
        && row.GetAttributeValue<EntityReference>(EngineEventRegardingLock.RightColumn)?.Id == rightId;

    private async Task<IReadOnlyList<Entity>> HoldersAsync(Guid candidateId, CancellationToken ct)
    {
        var query = new QueryExpression(EngineEventColumns.Table) { ColumnSet = new ColumnSet(HolderColumns), TopCount = DocketCandidate.MaxActionEntries + 1 };
        query.Criteria.FilterOperator = LogicalOperator.Or;
        query.Criteria.AddCondition(EngineEventColumns.Table + "id", ConditionOperator.In, ActionIdsOf(candidateId).Select(id => (object)id).ToArray());
        query.Criteria.AddCondition(EngineEventColumns.IntentKey, ConditionOperator.Equal, ClaimOf(candidateId));
        return (await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities;
    }
}
