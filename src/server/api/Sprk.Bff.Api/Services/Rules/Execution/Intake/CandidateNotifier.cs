using System.Globalization;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.Notifications;
using Sprk.Bff.Api.Services.Notifications.Envelopes;
using Sprk.Bff.Api.Services.Rules.Connectors;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Notify;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;

namespace Sprk.Bff.Api.Services.Rules.Execution.Intake;

/// <summary>What telling the people of one candidate came to.</summary>
internal enum CandidateNoticeAnswer
{
    /// <summary>At least one of them was told, now or earlier.</summary>
    Told,

    /// <summary>There is nobody, or every one of them is a person who cannot be told.</summary>
    NobodyCanBeTold,

    /// <summary>Nobody was told, and for at least one of them it is not known whether they can be.</summary>
    NotKnown,
}

/// <summary>The answer for all of a candidate's people together, and for how many of them a fault left it open: they are asked again.</summary>
internal sealed record CandidateNoticeResult(CandidateNoticeAnswer Answer, int Faults);

/// <summary>
/// Tells people about a docket candidate (spaarke-rules-engine-r1 task 500b): its confirmation was stopped, it was deleted before it was decided, or an office event
/// joined it after it was decided. Through THE rules notice delivery (<see cref="RulesNoticeDelivery"/>, ADR-047) and nothing else.
/// </summary>
/// <remarks>
/// <para><b>Who.</b> The person who decided it and its stored reviewer, each once; for a deleted one the reviewer its register entry names. Nobody else is looked for.</para>
/// <para><b>Each person, in this order.</b> (1) Their notice is there already: told, and nothing else is asked. (2) They may review the right now
/// (<see cref="ICandidateAccess.CanUserReadAsync"/>); if not, they cannot be told. (3) The delivery, with its own checks. A fault anywhere is not known, never an
/// answer, and does not stop the others.</para>
/// <para><b>Once.</b> The outbox row's id is made from the candidate, the occasion and the person (<see cref="NotifyHandler.OutboxRowIdFor"/>). The occasion of a
/// stop is its confirmation, so one that is confirmed again and stops again is a new notice. That of an event is the event's reference, which is in the hash and
/// nowhere else.</para>
/// <para><b>What a notice says.</b> The right, no rule, and one of three kinds with one fixed text each (<see cref="RulesNoticeEnvelope"/>). Nothing of the candidate:
/// no reason, date, code, band or method.</para>
/// <para>§11: <i>Existing</i> - <see cref="NotifyHandler"/> and <c>MissNotifier</c>. <i>Extension</i> - the first takes a rule's intent, the second an engine Task and
/// its slots; a candidate has neither. This class names the people and calls the shared delivery. <i>Cost of doing nothing</i> - a person who confirmed a candidate
/// does not learn that nothing was docketed, and an office event that joins a decided candidate is seen by nobody.</para>
/// </remarks>
internal sealed class CandidateNotifier
{
    private readonly ICandidateAccess _access;
    private readonly RunRecorder _register;
    private readonly OutboxService _outbox;
    private readonly RulesNoticeDelivery _delivery;
    private readonly ILogger<CandidateNotifier> _logger;

    public CandidateNotifier(
        ICandidateAccess access, RunRecorder register, ISystemUserIdentityResolver identities, IServiceScopeFactory scopes, OutboxService outbox,
        SignalRDeliveryService delivery, ILogger<CandidateNotifier> logger)
    {
        _access = access ?? throw new ArgumentNullException(nameof(access));
        _register = register ?? throw new ArgumentNullException(nameof(register));
        _outbox = outbox ?? throw new ArgumentNullException(nameof(outbox));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _delivery = new RulesNoticeDelivery(identities, scopes, outbox, delivery, _logger);
    }

    /// <summary>Tells the person who confirmed <paramref name="stopped"/> and its reviewer that the confirmation is not finished and is not tried again.</summary>
    internal Task<CandidateNoticeResult> TellStoppedAsync(DocketCandidate stopped, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(stopped);
        return TellAsync(
            stopped.Id, stopped.RightId, RulesNoticeEnvelope.CandidateStoppedOutcomeKind, StoppedKeyOf(stopped),
            [stopped.StoppedConfirmation?.By ?? stopped.DispositionedBy, stopped.OwnerId], ct);
    }

    /// <summary>Tells <paramref name="reviewer"/> that the candidate's row was deleted before it was decided. The entry of the register says so; the row is gone.</summary>
    internal Task<CandidateNoticeResult> TellDeletedAsync(Guid candidateId, Guid rightId, Guid? reviewer, CancellationToken ct) =>
        TellAsync(candidateId, rightId, RulesNoticeEnvelope.CandidateDeletedOutcomeKind, DeletedKeyOf(candidateId), [reviewer], ct);

    /// <summary>
    /// Tells the person who decided <paramref name="decided"/> and its reviewer that the office event <paramref name="signalRef"/> joined it since. When nobody can be
    /// told, it becomes a case for a docketing administrator (<see cref="RunCandidate.EventNotTold"/>). True when one of the two is done; otherwise the event has to be
    /// offered again.
    /// </summary>
    internal async Task<bool> TellEventJoinedAsync(DocketCandidate decided, string signalRef, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(decided);
        ArgumentException.ThrowIfNullOrWhiteSpace(signalRef);
        var result = await TellAsync(
            decided.Id, decided.RightId, RulesNoticeEnvelope.CandidateEventJoinedOutcomeKind, EventJoinedKeyOf(decided.Id, signalRef),
            [decided.DispositionedBy, decided.OwnerId], ct).ConfigureAwait(false);
        if (result.Answer != CandidateNoticeAnswer.NobodyCanBeTold)
            return result.Answer == CandidateNoticeAnswer.Told;

        try
        {
            return await _register.ChangeCandidateAsync(decided.Id, entry => entry with { EventNotTold = true }, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-INTAKE] candidate {CandidateId}: that nobody could be told was not recorded ({ExceptionType}).", decided.Id, ex.GetType().Name);
            return false;
        }
    }

    /// <summary>
    /// Tells the person who confirmed <paramref name="confirmed"/> and its reviewer that its Action is not what was confirmed. It names <paramref name="rightId"/>, the
    /// right it was confirmed for. Once per reason, until the Action was as confirmed in between (<see cref="RunCandidate.ActionRestored"/>).
    /// </summary>
    internal Task<CandidateNoticeResult> TellActionChangedAsync(DocketCandidate confirmed, Guid rightId, string reason, int restored, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(confirmed);
        return TellAsync(
            confirmed.Id, rightId, RulesNoticeEnvelope.CandidateActionChangedOutcomeKind, ActionChangedKeyOf(confirmed.Id, reason, restored),
            [confirmed.DispositionedBy, confirmed.OwnerId], ct);
    }

    /// <summary>The occasion of a changed Action: the candidate, the reason, and how often its Action was as confirmed again.</summary>
    internal static string ActionChangedKeyOf(Guid candidateId, string reason, int restored) =>
        string.Create(CultureInfo.InvariantCulture, $"{candidateId:D}|{reason}|{restored}|{RulesNoticeEnvelope.CandidateActionChangedOutcomeKind}");

    /// <summary>The occasion of a stop: the candidate and its confirmation, also when the candidate waits again since.</summary>
    internal static string StoppedKeyOf(DocketCandidate stopped) =>
        string.Create(CultureInfo.InvariantCulture, $"{stopped.Id:D}|{(stopped.StoppedConfirmation?.At ?? stopped.DispositionedAt)?.UtcTicks ?? 0}|{RulesNoticeEnvelope.CandidateStoppedOutcomeKind}");

    /// <summary>The occasion of a deletion: the candidate.</summary>
    internal static string DeletedKeyOf(Guid candidateId) => $"{candidateId:D}|{RulesNoticeEnvelope.CandidateDeletedOutcomeKind}";

    /// <summary>The occasion of an event: the candidate and the event's reference. Only for the hash of the row's id: it is never written or logged.</summary>
    internal static string EventJoinedKeyOf(Guid candidateId, string signalRef) => $"{candidateId:D}|{signalRef}|{RulesNoticeEnvelope.CandidateEventJoinedOutcomeKind}";

    private async Task<CandidateNoticeResult> TellAsync(
        Guid candidateId, Guid rightId, string kind, string occasion, IEnumerable<Guid?> people, CancellationToken ct)
    {
        var (told, faults) = (0, 0);
        foreach (var person in people.OfType<Guid>().Where(p => p != Guid.Empty).Distinct())
        {
            try
            {
                told += await TellOneAsync(candidateId, rightId, kind, occasion, person, ct).ConfigureAwait(false) ? 1 : 0;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                faults++;
                _logger.LogWarning("[RULES-INTAKE] candidate {CandidateId}: whether {RecipientId} can be told ({Kind}) is not known ({ExceptionType}); it is tried again.",
                    candidateId, person, kind, ex.GetType().Name);
            }
        }

        return new CandidateNoticeResult(
            told > 0 ? CandidateNoticeAnswer.Told : faults > 0 ? CandidateNoticeAnswer.NotKnown : CandidateNoticeAnswer.NobodyCanBeTold, faults);
    }

    /// <summary>Whether <paramref name="person"/> has the notice, now or already. False: they cannot be told. A fault is thrown.</summary>
    private async Task<bool> TellOneAsync(Guid candidateId, Guid rightId, string kind, string occasion, Guid person, CancellationToken ct)
    {
        var row = NotifyHandler.OutboxRowIdFor(occasion, person);
        if (await _outbox.ExistsAsync(row, person, ct).ConfigureAwait(false))
            return true;
        if (!await _access.CanUserReadAsync(rightId, person, ct).ConfigureAwait(false))
            return false;

        // There is no engine run: the candidate's id stands for it in the delivery's log lines.
        var pending = new RulesNoticeCounts();
        var refusal = await _delivery.DeliverAsync(
            new RulesNoticeRequest(
                row, person, (IpRightParents.RightTable, rightId), RuleKey: string.Empty, kind, RunId: candidateId, FinalDelivery: false, ExternalFaultIsTransient: true),
            pending, ct).ConfigureAwait(false);
        pending.Flush();
        return refusal is null;
    }
}
