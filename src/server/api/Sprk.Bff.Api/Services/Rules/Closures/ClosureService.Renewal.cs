using System.Globalization;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Ip;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;

namespace Sprk.Bff.Api.Services.Rules.Closures;

/// <summary>
/// spaarke-rules-engine-r1 task 405b part 1 (uac-r2 rulings of 2026-12-22): what closing a renewal period's due or grace Task adds to a close.
/// Completed means the period was paid, so IP is told (W5's outcome entry) before the period's completion Action is recorded; otherwise the planner
/// would still see the period open and plan it again.
/// </summary>
/// <remarks>
/// <para><b>Order.</b> After the route's Write check and the close's own origin, right and release checks: (1) Abandoned is refused
/// (<see cref="AbandonedRefusalAsync"/>), and so is Completed without a date (<see cref="ClosureCodes.CompletedDateRequired"/>: the date becomes IP's paid
/// date); (2) IP's own renewal row of the period is read: one that is missing or not trusted refuses a close as Completed and lets another outcome through,
/// saying so (<see cref="RenewalStep.RowProblem"/>), one whose period ended without a payment refuses Completed too, and one already paid skips steps 3 and
/// 5 and refuses any outcome but Completed; (3) the closure record is opened, or the open one read (<see cref="RunRecorder.OpenClosureAsync"/>); (4) the Task
/// and the record are written in ONE transaction, the record Completed with this close; (5) W5's outcome, dated by the record; (6) the completion Action,
/// keyed on the period. A fault or refusal in 5 keeps the close and records no Action; the same close again resumes there
/// (<see cref="ResumeRenewalAsync"/>). A refusal because the period was paid meanwhile, by its other Task for example, is not one: the close goes on as
/// already paid.</para>
/// <para><b>A period stated as closed by mistake</b> (task 405ad, rule 14a). When IP's row has a final outcome, <see cref="RenewalMistakeStatements"/> is asked
/// before that outcome is relied on. Stated: every outcome is refused, first close and repeat, and nothing is written
/// (<see cref="ClosureCodes.RenewalMistakeStated"/>). After the Task was written, a period that is paid by then is asked about again: when it is stated, no
/// completion Action is recorded and the answer says that the Task is closed. This does not depend on the switch: with it off, a close records the completion
/// Action all the same. An open period is not asked about.</para>
/// <para><b>An open Task's open record</b> is of a close that was never written. A later close replaces it in step 4, whoever opened it; the write is
/// conditional on the record's version this close read, so the earlier one, if it is only late, then writes nothing. A Completed record of a Task that is
/// still open when read again means the Task was reopened: that is a person's to look at (<see cref="ClosureCodes.ClosedTaskReopened"/>). One of a Task that
/// is closed by then is another close's, which was only faster (<see cref="ClosureCodes.RowChanged"/>).</para>
/// <para><b>Switch.</b> <see cref="IpRenewalsOptions"/>. Off: none of steps 1, 2, 3 and 5 runs (IP's row is read only for the question above), step 4 writes the Task alone, and step 5, the one write to
/// IP, also refuses by itself (<see cref="RecordRenewalPaidAsync"/>), and a close without a date is dated today. The completion Action is keyed on the
/// period in both switch states (uac-r2 ruling, 2026-12-22): a key per Task while it is off would give the period a second Action once it is on.</para>
/// <para><b>What a caller learns.</b> A stable code, and whether the period was already paid. Never a date IP holds or who closed the Task.</para>
/// </remarks>
internal sealed partial class ClosureService
{
    /// <summary>The form of <see cref="RunClosure.CompletedOn"/>.</summary>
    private const string RecordDateFormat = "yyyy-MM-dd";

    /// <summary>One renewal Task's close, as checked. <see cref="AlreadyPaid"/>: IP's row of the period is paid, so there is no record and IP is not told.</summary>
    internal sealed record RenewalClose(Guid RightId, int Period, RunClosure Closure, bool AlreadyPaid)
    {
        /// <summary>The Task's open closure record, still to be completed. Null when there is none to complete.</summary>
        public ClosureRecord? OpenRecord { get; init; }

        /// <summary>The closure's date: what IP is told, and what the completion Action is dated.</summary>
        public DateOnly PaidOn => DateOnly.ParseExact(Closure.CompletedOn, RecordDateFormat, CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// A step's answer: the renewal close to go on with, a refusal, or neither (this close tells IP nothing and has no record). <see cref="RowProblem"/>: the
    /// close goes through as another outcome than Completed although IP's row is missing or not trusted, and this code says which.
    /// </summary>
    private readonly record struct RenewalStep(RenewalClose? Close = null, ClosureResult? Refusal = null, string? RowProblem = null);

    /// <summary>What IP's own row of one renewal period says (<see cref="RenewalStateAsync"/>).</summary>
    internal enum RenewalState
    {
        /// <summary>The read faulted.</summary>
        Unreadable,

        /// <summary>No row at the id of this right and period.</summary>
        Missing,

        /// <summary>A row is there, but it is not this application's own row of this right and period.</summary>
        Untrusted,

        /// <summary>No outcome yet, or on hold.</summary>
        Unpaid,

        /// <summary>A final outcome that is not a payment (not payable, abandoned, cancelled, not paid): the period cannot be recorded as paid.</summary>
        Ended,

        Paid,
    }

    /// <summary>What <paramref name="outcome"/>, the outcome on a trusted row, says of its period.</summary>
    internal static RenewalState StateOf(long? outcome) =>
        IpFactCodes.IsPaidOutcome(outcome) ? RenewalState.Paid : IpFactCodes.IsOpenOutcome(outcome) ? RenewalState.Unpaid : RenewalState.Ended;

    /// <summary>The code of a row a close cannot rely on; null for every other state.</summary>
    private static string? RowProblemOf(RenewalState state) => state switch
    {
        RenewalState.Missing => ClosureCodes.RenewalMissing,
        RenewalState.Untrusted => ClosureCodes.RenewalUntrusted,
        _ => null,
    };

    /// <summary>Whether the engine may write to IP's renewal records here (default off; a host without the options is off).</summary>
    private bool RenewalWritesOn => _services.GetService<IOptions<IpRenewalsOptions>>()?.Value.Enabled == true;

    /// <summary>Task 405ad: the one place that says whether a period is stated as closed by mistake.</summary>
    private RenewalMistakeStatements Statements() => _services.GetRequiredService<RenewalMistakeStatements>();

    /// <summary>
    /// Rule 14a, part 1: the refusal of a Task whose period is stated as closed by mistake, for every outcome; the answer of an unreadable row when that cannot be
    /// told; null when it is not stated, or when <paramref name="state"/> is no final outcome (then nothing is read).
    /// </summary>
    private async Task<RenewalStep?> MistakeRefusalAsync(Guid taskId, Guid rightId, int period, RenewalState state, CancellationToken ct)
    {
        if (state is not (RenewalState.Paid or RenewalState.Ended))
            return null;
        switch (await Statements().OfPeriodAsync(rightId, period, ct).ConfigureAwait(false))
        {
            case RenewalMistake.NotStated:
                return null;
            case RenewalMistake.Stated:
                _logger.LogInformation("[RULES-CLOSE] Task {TaskId}: its period is stated as closed by mistake ({Code}); nothing written.", taskId, ClosureCodes.RenewalMistakeStated);
                return Conflict(ClosureCodes.RenewalMistakeStated,
                    "Somebody stated that this renewal period was closed by mistake. Record the true outcome on the renewal first. Nothing was closed.");
            default:
                return StateUnavailable(taskId);
        }
    }

    /// <summary>
    /// <see cref="MistakeRefusalAsync"/> while the switch is off: only this question is asked then. A host without the renewal options has no renewals at all, and
    /// is not asked.
    /// </summary>
    private async Task<RenewalStep?> MistakeRefusalWhileOffAsync(Guid taskId, Guid rightId, int period, Guid app, CancellationToken ct)
    {
        if (_services.GetService<IOptions<IpRenewalsOptions>>() is null)
            return null;
        var state = await RenewalStateAsync(rightId, period, app, ct).ConfigureAwait(false);
        return state == RenewalState.Unreadable ? StateUnavailable(taskId) : await MistakeRefusalAsync(taskId, rightId, period, state, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// R2.4: abandoning a renewal due or grace Task is a decision to let the right lapse, which IP must record through the decision flow (task 410). When IP
    /// already shows the period paid there is nothing left to decide, and the answer says that instead. Null for any other member or outcome, and while the
    /// switch is off.
    /// </summary>
    private async Task<ClosureResult?> AbandonedRefusalAsync(
        Guid taskId, Guid rightId, string memberKey, ContentCompletionOutcome outcome, Guid app, CancellationToken ct)
    {
        if (outcome != ContentCompletionOutcome.Abandoned || RenewalTaskMember.DueOrGracePeriodOf(memberKey) is not { } period || !RenewalWritesOn)
            return null;
        var state = await RenewalStateAsync(rightId, period, app, ct).ConfigureAwait(false);
        if (await MistakeRefusalAsync(taskId, rightId, period, state, ct).ConfigureAwait(false) is { } stated)
            return stated.Refusal;
        if (state == RenewalState.Paid)
            return ContradictsPaid(taskId);

        _logger.LogInformation("[RULES-CLOSE] Task {TaskId}: abandoning a renewal needs a decision ({Code}); nothing written.", taskId, ClosureCodes.RenewalDecisionRequired);
        return ClosureResult.Refused(StatusCodes.Status400BadRequest, ClosureCodes.RenewalDecisionRequired,
            "A renewal task cannot be closed as Abandoned here; record the decision not to renew instead.");
    }

    /// <summary>The renewal period a lone due or grace Task is for; null for a block member and every other Task. Asked by every path that closes a Task or finishes a close.</summary>
    internal static int? RenewalPeriodOf(string? blockId, string? memberKey) => blockId is null ? RenewalTaskMember.DueOrGracePeriodOf(memberKey) : null;

    /// <summary>
    /// Steps 2 and 3 of a first close of an open Task, before anything is written to it. A close as anything but Completed tells IP nothing and opens no
    /// record, but it still replaces one that is open, and it is refused when IP shows the period paid. A period that is stated as closed by mistake refuses
    /// every outcome.
    /// </summary>
    private async Task<RenewalStep> BeginRenewalAsync(
        VerifiedEngineRow task, Guid action, Guid app, Guid rightId, int? period, ContentCompletionOutcome outcome, DateOnly completedOn, ClosureCaller caller, CancellationToken ct)
    {
        if (period is not { } number)
            return default;
        if (!RenewalWritesOn)
            return await MistakeRefusalWhileOffAsync(task.EventId, rightId, number, app, ct).ConfigureAwait(false) ?? default;

        var asPaid = outcome == ContentCompletionOutcome.Completed;
        if (asPaid && AnotherRight(task, rightId) is { } anotherRight)
            return anotherRight;

        var state = await RenewalStateAsync(rightId, number, app, ct).ConfigureAwait(false);
        var rowProblem = RowProblemOf(state);
        if (state == RenewalState.Unreadable)
            return StateUnavailable(task.EventId);
        if (await MistakeRefusalAsync(task.EventId, rightId, number, state, ct).ConfigureAwait(false) is { } stated)
            return stated;
        if (rowProblem is not null && asPaid)
        {
            _logger.LogWarning("[RULES-CLOSE] Task {TaskId}: IP's renewal row of its period needs correcting ({Code}); nothing written.", task.EventId, rowProblem);
            return Conflict(rowProblem, state == RenewalState.Missing
                ? "There is no renewal record for this Task's period. The renewal record needs correcting before this can be recorded as paid. Nothing was closed."
                : "The renewal record of this Task's period could not be verified. It needs correcting before this can be recorded as paid. Nothing was closed.");
        }

        if (state == RenewalState.Paid && !asPaid)
            return new RenewalStep(Refusal: ContradictsPaid(task.EventId));
        if (state == RenewalState.Ended && asPaid)
        {
            // IP would refuse this for good after the Task was closed, so it is refused while nothing is written.
            _logger.LogInformation("[RULES-CLOSE] Task {TaskId}: its period can no longer be recorded as paid ({Code}); nothing written.", task.EventId, ClosureCodes.RenewalEnded);
            return Conflict(ClosureCodes.RenewalEnded,
                "The renewal of this period has ended without a payment, so this Task cannot be closed as Completed. Check the renewal. Nothing was closed.");
        }

        var close = new RenewalClose(
            rightId, number, ClosureOf(task, outcome, completedOn, caller) with { RenewalRowProblem = rowProblem }, AlreadyPaid: state == RenewalState.Paid);
        if (close.AlreadyPaid)
            return new RenewalStep(close);

        ClosureRecord? record;
        try
        {
            record = asPaid
                ? await _runs.OpenClosureAsync(action, rightId, close.Closure, ct).ConfigureAwait(false)
                : await _runs.ReadClosureAsync(action, rightId, task.EventId, ct).ConfigureAwait(false);
        }
        catch (RulesRunRefusedException ex)
        {
            return RecordRefused(task.EventId, ex);
        }

        if (record is null)
            return new RenewalStep(RowProblem: rowProblem);
        if (record.IsCompleted)
        {
            // The record is completed in the write that closes the Task, and the Task was read before it: read again, it says which of the two this is.
            if (await ReadTaskAsync(task.EventId, ct).ConfigureAwait(false) is not { } current || !IsOpen(current))
            {
                _logger.LogInformation("[RULES-CLOSE] Task {TaskId}: closed by another close meanwhile ({Code}); nothing written.", task.EventId, ClosureCodes.RowChanged);
                return Conflict(ClosureCodes.RowChanged, "The Task changed while it was closed. Try again.");
            }

            _logger.LogWarning("[RULES-CLOSE] Task {TaskId}: open, but its closure record is completed ({Code}); nothing written.", task.EventId, ClosureCodes.ClosedTaskReopened);
            return Conflict(ClosureCodes.ClosedTaskReopened, "The Task was closed before and has been opened again. Someone must check it before it can be closed.");
        }

        return new RenewalStep(close with { OpenRecord = record }, RowProblem: rowProblem);
    }

    /// <summary>
    /// A repeat of a Completed close already written (a repeat as another outcome only says again that IP's row needs correcting, when it does; for every
    /// Task that is no renewal, and while the switch is off, only the close's stored date is checked). It never
    /// opens a record, so a Task set to Completed natively has none and is refused, unless IP already shows the period paid, which needs none. An open record
    /// is finished only when its outcome, closer, date and member key are this repeat's (uac-r2 ruling 1). A Completed record needs no closer: it is resumed
    /// by anyone who may write the Task, on the RECORD's date, whatever the Task's own date says by now (a person can edit or clear that one).
    /// </summary>
    /// <param name="closedOn">The date on the Task, used when no Completed record of this close gives one. Null: it cannot be read.</param>
    /// <param name="asked">The date the repeat names, if any: another than the close's is a conflict.</param>
    private async Task<RenewalStep> ResumeRenewalAsync(
        VerifiedEngineRow task, Guid action, Guid app, Guid rightId, int? period, ContentCompletionOutcome outcome, DateOnly? closedOn, DateOnly? asked, ClosureCaller caller,
        CancellationToken ct)
    {
        var isRenewal = period is not null && RenewalWritesOn;
        if (!isRenewal || outcome != ContentCompletionOutcome.Completed)
        {
            var read = isRenewal ? await RenewalStateAsync(rightId, period!.Value, app, ct).ConfigureAwait(false) : default(RenewalState?);
            var refusedAsStated = read is { } known ? await MistakeRefusalAsync(task.EventId, rightId, period!.Value, known, ct).ConfigureAwait(false)
                : period is { } off ? await MistakeRefusalWhileOffAsync(task.EventId, rightId, off, app, ct).ConfigureAwait(false)
                : null;
            if (refusedAsStated is { } statedElsewise)
                return statedElsewise;

            // No record gives this close's date, so the Task's own is the only one.
            if (CloseDateRefusal(task.EventId, closedOn, asked) is { } refused)
                return new RenewalStep(Refusal: refused);
            return read is { } row ? new RenewalStep(RowProblem: RowProblemOf(row)) : default;
        }

        if (AnotherRight(task, rightId) is { } anotherRight)
            return anotherRight;

        var number = period!.Value;
        var state = await RenewalStateAsync(rightId, number, app, ct).ConfigureAwait(false);
        if (state == RenewalState.Unreadable)
            return StateUnavailable(task.EventId);
        if (await MistakeRefusalAsync(task.EventId, rightId, number, state, ct).ConfigureAwait(false) is { } stated)
            return stated;

        var alreadyPaid = state == RenewalState.Paid;
        ClosureRecord? record;
        try
        {
            record = await _runs.ReadClosureAsync(action, rightId, task.EventId, ct).ConfigureAwait(false);
        }
        catch (RulesRunRefusedException ex)
        {
            if (!alreadyPaid)
                return RecordRefused(task.EventId, ex);
            record = null; // Paid needs no record, so one that cannot be trusted neither helps nor stops it.
        }

        if (record is { IsCompleted: true } && IsSameClose(record.Closure, task.MemberKey, outcome.ToString()))
        {
            var recorded = new RenewalClose(rightId, number, record.Closure, alreadyPaid);
            return CloseDateRefusal(task.EventId, recorded.PaidOn, asked) is { } anotherDate ? new RenewalStep(Refusal: anotherDate) : new RenewalStep(recorded);
        }

        if (CloseDateRefusal(task.EventId, closedOn, asked) is { } dateRefused)
            return new RenewalStep(Refusal: dateRefused);

        var close = new RenewalClose(rightId, number, ClosureOf(task, outcome, closedOn!.Value, caller), alreadyPaid);
        if (close.AlreadyPaid)
            return new RenewalStep(close);

        if (record is null)
        {
            // Every close this route writes stamps its own run id with the status, and its record is in that same write unless the switch was off or IP
            // showed the period paid. So a Task that carries this close's run id and has no record is one of those two. The run id is not proof, and nothing
            // is granted on it: both answers refuse, and they differ only in what they tell the person to do.
            if (string.Equals(Text(task.Row, EngineEventColumns.RunId), ClosureRunId.For(task.EventId, CompletionOutcomeChoice.Of(outcome)).ToString("D"), StringComparison.OrdinalIgnoreCase))
            {
                _logger.LogWarning("[RULES-CLOSE] Task {TaskId}: closed without a closure record ({Code}); nothing recorded.", task.EventId, ClosureCodes.ClosedWithoutRenewalRecord);
                return Conflict(ClosureCodes.ClosedWithoutRenewalRecord,
                    "This Task was closed without a renewal record. Reopen it and close it again, or ask an administrator to check the renewal.");
            }

            _logger.LogWarning("[RULES-CLOSE] Task {TaskId}: a repeat close found no closure record; nothing recorded.", task.EventId);
            return Conflict(ClosureCodes.ClosureRecordMissing, "The Task was not closed here, so its next steps cannot be started from it.");
        }

        if (record.IsCompleted || record.Closure != close.Closure)
        {
            _logger.LogWarning("[RULES-CLOSE] Task {TaskId}: a repeat close does not match its closure record; the record is left as it is.", task.EventId);
            return Conflict(ClosureCodes.ClosureRecordMismatch,
                "The Task's close was recorded with another outcome or date or by another person, so it cannot be finished with this one.");
        }

        return new RenewalStep(close with { OpenRecord = record });
    }

    /// <summary>Whether <paramref name="closure"/> is a close of this member as this outcome, whoever closed it and on whatever date.</summary>
    private static bool IsSameClose(RunClosure closure, string? memberKey, string outcome) =>
        string.Equals(closure.MemberKey, memberKey, StringComparison.Ordinal) && string.Equals(closure.Outcome, outcome, StringComparison.Ordinal);

    private static RunClosure ClosureOf(VerifiedEngineRow task, ContentCompletionOutcome outcome, DateOnly on, ClosureCaller caller) =>
        new(task.EventId, task.MemberKey!, outcome.ToString(), on.ToString(RecordDateFormat, CultureInfo.InvariantCulture), caller.SystemUserId);

    /// <summary>A refusal when the Task is not the engine's own about <paramref name="rightId"/>, the right the close is about; otherwise null.</summary>
    private RenewalStep? AnotherRight(VerifiedEngineRow task, Guid rightId)
    {
        if (task.RightId == rightId)
            return null;

        _logger.LogWarning("[RULES-CLOSE] Task {TaskId}: it is not about its Action's right; nothing written.", task.EventId);
        return new RenewalStep(Refusal: ClosureResult.Refused(StatusCodes.Status422UnprocessableEntity, ClosureCodes.StampMismatch,
            "The Task's rules marking does not match the Action it names, so it cannot be closed here."));
    }

    private RenewalStep StateUnavailable(Guid taskId)
    {
        _logger.LogWarning("[RULES-CLOSE] Task {TaskId}: the renewal's state could not be read; nothing written.", taskId);
        return new RenewalStep(Refusal: ClosureResult.Refused(StatusCodes.Status503ServiceUnavailable, ClosureCodes.RenewalStateUnavailable,
            "The renewal's state could not be read now. Try again."));
    }

    private ClosureResult ContradictsPaid(Guid taskId)
    {
        _logger.LogInformation("[RULES-CLOSE] Task {TaskId}: its period is already paid ({Code}); nothing written.", taskId, ClosureCodes.RenewalAlreadyPaid);
        return ClosureResult.Refused(StatusCodes.Status409Conflict, ClosureCodes.RenewalAlreadyPaid,
            "The fee for this period is already recorded as paid, so this Task can only be closed as Completed.");
    }

    /// <summary>
    /// uac-r2 items 3 and 6 (2026-12-22): what IP's row of exactly this right and period says (<see cref="IpRenewalRowReader"/>). A row that is not this
    /// application's own is <see cref="RenewalState.Untrusted"/>, which W5 refuses too. Another period's payment says nothing here, and only the state
    /// leaves here, never the row's date.
    /// </summary>
    private async Task<RenewalState> RenewalStateAsync(Guid rightId, int period, Guid app, CancellationToken ct)
    {
        var row = await IpRenewalRowReader.ReadAsync(_dataverse, rightId, period, app, ct).ConfigureAwait(false);
        switch (row.State)
        {
            case IpRenewalRowState.Found:
                return StateOf(row.Outcome);
            case IpRenewalRowState.Missing:
                return RenewalState.Missing;
            case IpRenewalRowState.Untrusted:
                return RenewalState.Untrusted;
            default:
                _logger.LogWarning("[RULES-CLOSE] Right {RightId}: the renewal row read faulted ({ExceptionType}).", rightId, row.FaultType);
                return RenewalState.Unreadable;
        }
    }

    /// <summary>
    /// Step 5, after the close was written: tells IP the period is paid, unless it was already or the close is not as Completed. A repeat first completes the
    /// record it found open. The answer is the close to record the completion Action for, with the date it stands on and whether the period was already paid;
    /// or a refusal: the close is kept, no completion Action is recorded, and the answer says why.
    /// </summary>
    /// <remarks>
    /// <para>A record this call did not complete is read again: another close completed it first, so its date is the one that counts, never the date this call
    /// came with. When the record is not a Completed one of this close, the Task may be closed all the same, by an earlier call or by another person: that
    /// is <see cref="ClosureCodes.FinishChanged"/>, never <see cref="ClosureCodes.RowChanged"/>, which says that nothing was written.</para>
    /// <para>IP refuses a period that has an outcome. When its row shows the period paid, by the close of the period's other Task or another channel, the
    /// payment is recorded and only the Action is left to do.</para>
    /// <para>Rule 14a, part 2: a period that is paid already, or by then, is asked about first. When it is stated as closed by mistake it is not taken as paid: the
    /// Task is closed, no completion Action is recorded, and the answer says that the true outcome is still to be recorded.</para>
    /// </remarks>
    /// <param name="afterWrite">Never the request's token (<see cref="AfterWriteLimit"/>): when it ends, the renewal was not recorded.</param>
    private async Task<RenewalStep> FinishRenewalAsync(RenewalClose? close, Guid action, Guid app, CancellationToken afterWrite)
    {
        if (close is null || close.Closure.Outcome != nameof(ContentCompletionOutcome.Completed))
            return new RenewalStep(close);

        var taskId = close.Closure.TaskId;
        if (close.AlreadyPaid)
            return await StatedAfterCloseAsync(close, reason: null, afterWrite).ConfigureAwait(false) ?? new RenewalStep(close);

        IpRenewalWriteResult written;
        var state = RenewalState.Unpaid;
        try
        {
            if (close.OpenRecord is { } open && await _runs.CompleteClosureAsync(open, afterWrite).ConfigureAwait(false) != RunWriteOutcome.Written)
            {
                var stored = await _runs.ReadClosureAsync(action, close.RightId, taskId, afterWrite).ConfigureAwait(false);
                if (stored is not { IsCompleted: true } || !IsSameClose(stored.Closure, close.Closure.MemberKey, close.Closure.Outcome))
                {
                    _logger.LogWarning("[RULES-CLOSE] Task {TaskId}: its closure record changed while it was finished ({Code}); nothing recorded.", taskId, ClosureCodes.FinishChanged);
                    return Conflict(ClosureCodes.FinishChanged,
                        "The Task may be closed, but its next steps are not confirmed. Close it again with the same outcome.");
                }

                close = close with { Closure = stored.Closure };
            }

            written = await RecordRenewalPaidAsync(close, afterWrite).ConfigureAwait(false);
            if (written.Outcome == IpRenewalWriteOutcome.Refused)
                state = await RenewalStateAsync(close.RightId, close.Period, app, afterWrite).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError("[RULES-CLOSE] Task {TaskId}: closed, but the renewal was not recorded ({ExceptionType}); no completion Action.", taskId, ex.GetType().Name);
            return NotRecorded(null);
        }

        switch (written.Outcome)
        {
            case IpRenewalWriteOutcome.Written or IpRenewalWriteOutcome.Updated or IpRenewalWriteOutcome.AlreadyWritten:
                return new RenewalStep(close);
            case IpRenewalWriteOutcome.Refused when state == RenewalState.Paid
                                                   && await StatedAfterCloseAsync(close, written.Code, afterWrite).ConfigureAwait(false) is { } stated:
                return stated;
            case IpRenewalWriteOutcome.Refused when state == RenewalState.Paid:
                _logger.LogInformation("[RULES-CLOSE] Task {TaskId}: closed; its period was paid meanwhile ({ReasonCode}).", taskId, written.Code);
                return new RenewalStep(close with { AlreadyPaid = true });
            case IpRenewalWriteOutcome.Refused when state == RenewalState.Unreadable: // Whether it is paid is not known, so this is no final answer.
            case IpRenewalWriteOutcome.Unavailable:
                _logger.LogWarning("[RULES-CLOSE] Task {TaskId}: closed, but the renewal was not recorded now ({ReasonCode}); no completion Action.", taskId, written.Code);
                return NotRecorded(written.Code);
            default:
                _logger.LogWarning("[RULES-CLOSE] Task {TaskId}: closed, but the renewal was refused ({ReasonCode}); no completion Action.", taskId, written.Code);
                return new RenewalStep(Refusal: ClosureResult.Refused(StatusCodes.Status422UnprocessableEntity, ClosureCodes.RenewalRefused,
                    "The Task was closed, but the renewal could not be recorded as paid, so its next period was not planned. Check the renewal.", written.Code));
        }

    }

    private static RenewalStep NotRecorded(string? reason) => new(Refusal: ClosureResult.Refused(StatusCodes.Status503ServiceUnavailable, ClosureCodes.RenewalNotRecorded,
        "The Task was closed, but the renewal was not recorded as paid yet. Close it again with the same outcome to retry.", reason));

    /// <summary>
    /// Rule 14a, part 2: the answer when a period that IP shows as paid is stated as closed by mistake and the Task is closed by now; the one of a renewal that is not
    /// recorded yet when that cannot be told; null when it is not stated. <paramref name="afterWrite"/> is never the request's token, so its end is no answer either.
    /// </summary>
    private async Task<RenewalStep?> StatedAfterCloseAsync(RenewalClose close, string? reason, CancellationToken afterWrite)
    {
        RenewalMistake mistake;
        try
        {
            mistake = await Statements().OfPeriodAsync(close.RightId, close.Period, afterWrite).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            mistake = RenewalMistake.CannotTell;
        }

        switch (mistake)
        {
            case RenewalMistake.NotStated:
                return null;
            case RenewalMistake.Stated:
                _logger.LogWarning("[RULES-CLOSE] Task {TaskId}: closed, but its period is stated as closed by mistake ({Code}); no completion Action.",
                    close.Closure.TaskId, ClosureCodes.RenewalMistakeStated);
                return new RenewalStep(Refusal: ClosureResult.Refused(StatusCodes.Status422UnprocessableEntity, ClosureCodes.RenewalMistakeStated,
                    "The Task was closed. Somebody stated that this renewal period was closed by mistake, so its next step was not planned. Record the true outcome on the renewal.", reason));
            default:
                _logger.LogWarning("[RULES-CLOSE] Task {TaskId}: closed, but whether its period is stated as closed by mistake could not be read; no completion Action.",
                    close.Closure.TaskId);
                return NotRecorded(reason);
        }
    }

    /// <summary>
    /// W5's outcome entry: the ONE engine call of it and of its input's factory (<c>IpRenewalDecisionWriterCallerGuardTests</c>). IP asks the engine back
    /// whether the Task was closed (<see cref="EngineRenewalTaskConfirmation"/>), so nothing here is taken on trust.
    /// </summary>
    /// <remarks>
    /// The switch is read here too (uac-r2, 2026-12-22: every engine write to IP's renewal records refuses by itself when it is off), so a caller that
    /// skips those checks still cannot write. Off: <see cref="RaiseRenewalHandler.Codes.SwitchedOff"/> and IP's writer is never asked for.
    /// Unavailable, not Refused: the person's close is written by now, so it is held, and the same close again finishes it. Internal for that test only.
    /// </remarks>
    internal async Task<IpRenewalWriteResult> RecordRenewalPaidAsync(RenewalClose close, CancellationToken ct)
    {
        var renewalId = IpRenewalRowId.RowIdOf(close.RightId, designItemId: null, close.Period);
        if (!RenewalWritesOn)
        {
            _logger.LogWarning("[RULES-CLOSE] Task {TaskId}: IP not told of its renewal ({Code}).", close.Closure.TaskId, RaiseRenewalHandler.Codes.SwitchedOff);
            return new IpRenewalWriteResult(IpRenewalWriteOutcome.Unavailable, renewalId, RaiseRenewalHandler.Codes.SwitchedOff, IpRenewalPeriodStanding.Open);
        }

        return await _services.GetRequiredService<IpRenewalDecisionWriter>()
            .RecordOutcomeAsync(IpRenewalDecisionInput.ForOutcome(renewalId, close.PaidOn, close.Closure.TaskId, Now()), ct).ConfigureAwait(false);
    }

    private DateTimeOffset Now() => (_services.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow();

    private static RenewalStep Conflict(string code, string detail) => new(Refusal: ClosureResult.Refused(StatusCodes.Status409Conflict, code, detail));

    private RenewalStep RecordRefused(Guid taskId, RulesRunRefusedException ex)
    {
        _logger.LogWarning("[RULES-CLOSE] Task {TaskId}: its closure record was refused ({Reason}); the record is left as it is.", taskId, ex.Reason);
        return new RenewalStep(Refusal: ClosureResult.Refused(StatusCodes.Status422UnprocessableEntity, ClosureCodes.ClosureRecordUntrusted,
            "The record of the Task's close cannot be trusted, so the Task cannot be closed here."));
    }
}
