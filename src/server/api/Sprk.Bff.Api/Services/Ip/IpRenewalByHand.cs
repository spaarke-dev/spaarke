using System.Globalization;
using System.Text.Json;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ip.Engine;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Signals;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>
/// spaarke-ip-module-r1, close a renewal period by hand: what the routes under <c>/api/ip/renewals/{id}</c> do for a person. This part has what they share; each
/// route has its own part.
/// </summary>
/// <remarks>
/// <para><b>Order, the same for each route.</b> (1) The request's shape. (2) The caller: who they are, and their rights on the renewal's right, asked as the
/// caller. For that only the row's lookup to its right is read, as the application. A renewal that is not there and a right the caller may not use give ONE
/// answer (404), whatever comes after. (3) <see cref="IpRenewalCloseAvailability"/>, with the outcome the person chose. Then the caller's rights on the renewal
/// rows (<see cref="IpRenewalReadRights"/>), with the same 404. (4) Only now the row's content, the rules, and for a close or a decision whether the right is under one
/// family. (5) The Decision Record. (6) W5 (<see cref="IpRenewalDecisionWriter"/>), the only writer of the row, which judges everything again under the right's
/// lease and asks there again whether the caller may change the row. (7) The raise to the rules engine. Nothing is written before (5).</para>
/// <para><b>From (5) on the request's cancellation is not used</b>: a person who leaves the page stops neither the write nor the raise that follows it. And from
/// there a fault is never answered with "the period was not changed" (<see cref="FromTheWriteOnAsync"/>). A refusal by W5 is: its Decision Record exists then, and
/// the row is as it was. The decision route has no step (5) and no step (7): W5 has the Decision Record written itself, and nothing is raised
/// (<c>ChangeDecisionAsync</c>).</para>
/// <para><b>A repeat</b> of a request that was carried out writes nothing and raises again under the same key: that is how a raise that was lost is repaired. A
/// repeated close or true outcome does not raise while the period is stated as closed by mistake, or while that cannot be read. When W5 is busy or loses its lease on a repeat,
/// the answer is that the change is not confirmed, never that the period was not changed.</para>
/// <para><b>Answers</b> are ProblemDetails with a stable code and a text for the person, which has no internal code of the server's checks. <b>Logs</b> carry ids and codes only; a
/// reason, a reference and a Task's name are never logged (ADR-015).</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> Existing: <see cref="IpStageChange"/>, whose pattern this follows. Extension: that one writes
/// the right as the caller's change and asks for Append; this writes a renewal through W5 and must not tell a caller without access that the renewal exists.
/// Cost of doing nothing: no route closes a period by hand, and a period closed by mistake cannot be corrected.</para>
/// </remarks>
internal sealed partial class IpRenewalByHand
{
    private const string Tag = "[IP-RENEWAL-BY-HAND]";
    private const string RightSet = "sprk_iprights";
    private const string EventSet = "sprk_events";

    /// <summary>The access question itself could not be asked: the caller is not known, the row's right could not be read, or the rights were not answered.</summary>
    internal const string CallerUnknownCode = "ip_renewal_by_hand.caller_unknown";
    internal const string RightNotReadCode = "ip_renewal_by_hand.right_not_read";
    internal const string RightsNotAnsweredCode = "ip_renewal_by_hand.rights_not_answered";

    /// <summary>True before the Decision Record is written and after it: only W5 changes the period.</summary>
    private const string NotChanged = "so the period was not changed.";
    private const string MakeActiveFirst =
        "A right that is closed must be made active again first: a lapsed right by its reinstatement, any other by a change of its stage.";

    private readonly IGenericEntityService _entities;
    private readonly CallerRecordAccessProbe _callerAccess;
    private readonly IpRenewalCloseAvailability _availability;
    private readonly IIpRenewalCloseInProgress _inProgress;
    private readonly DecisionRecordWriter _records;
    private readonly IpRenewalDecisionWriter _decisions;
    private readonly IpReinstatementReader _reinstatements;
    private readonly IpClosedByMistakeReader _mistakes;
    private readonly IIpRulesEngineGateway _gateway;
    private readonly TimeProvider _time;
    private readonly ILogger<IpRenewalByHand> _logger;

    public IpRenewalByHand(
        IGenericEntityService entities, CallerRecordAccessProbe callerAccess, IpRenewalCloseAvailability availability, IIpRenewalCloseInProgress inProgress,
        DecisionRecordWriter records, IpRenewalDecisionWriter decisions, IpReinstatementReader reinstatements, IpClosedByMistakeReader mistakes,
        IIpRulesEngineGateway gateway, ILogger<IpRenewalByHand> logger, TimeProvider? time = null)
    {
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _callerAccess = callerAccess ?? throw new ArgumentNullException(nameof(callerAccess));
        _availability = availability ?? throw new ArgumentNullException(nameof(availability));
        _inProgress = inProgress ?? throw new ArgumentNullException(nameof(inProgress));
        _records = records ?? throw new ArgumentNullException(nameof(records));
        _decisions = decisions ?? throw new ArgumentNullException(nameof(decisions));
        _reinstatements = reinstatements ?? throw new ArgumentNullException(nameof(reinstatements));
        _mistakes = mistakes ?? throw new ArgumentNullException(nameof(mistakes));
        _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _time = time ?? TimeProvider.System;
    }

    /// <summary>A caller whose rights on the renewal's right were confirmed.</summary>
    private sealed record Caller(Guid RenewalId, Guid RightId, Guid Person, string? Token);

    /// <summary>What a person is told instead of the change.</summary>
    internal sealed record Refusal(int Status, string Code, string Detail);

    // =====================================================================================
    // Who asks
    // =====================================================================================

    /// <summary>
    /// Step (2): the caller, with Read on the right of <paramref name="renewalId"/>, and Write for a change. The caller is identified before anything is read. A
    /// row that is not there has its rights asked as well, of an id that is no right, so the answer and the time it takes are those of a denied one. A check
    /// that was not answered is a retry and never a yes.
    /// </summary>
    /// <param name="unansweredIsNotFound">A check that was not answered gives the answer of a renewal that is not there, as <see cref="NotThereAsync"/> gives it.
    /// The log keeps its code.</param>
    private async Task<(Caller? Caller, Refusal? Refusal)> CallerOfAsync(
        Guid renewalId, string? token, bool writes, CancellationToken ct, bool unansweredIsNotFound = false)
    {
        async Task<(Caller?, Refusal?)> NotChecked(string code, Exception? fault = null)
        {
            _logger.LogError("{Tag} access not checked | RenewalId: {RenewalId} | Code: {Code} | Exception: {ExceptionType}",
                Tag, renewalId, code, fault?.GetType().Name ?? "none");
            if (unansweredIsNotFound)
                return (null, await NotThereAsync(renewalId, token, ct).ConfigureAwait(false));
            return (null, new Refusal(StatusCodes.Status503ServiceUnavailable, IpErrorCodes.RenewalAccessNotChecked,
                $"Whether you may use this renewal could not be checked, {NotChanged} Try again in a few minutes."));
        }

        if (await _callerAccess.GetCallerSystemUserIdAsync(token, ct).ConfigureAwait(false) is not { } person || person == Guid.Empty)
            return await NotChecked(CallerUnknownCode).ConfigureAwait(false);

        Guid? right;
        try
        {
            right = await IpRenewalHistorySource.ReadRightOfAsync(_entities, renewalId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return await NotChecked(RightNotReadCode, ex).ConfigureAwait(false);
        }

        var needed = writes ? AccessRights.Read | AccessRights.Write : AccessRights.Read;
        if (await _callerAccess.GetCallerRightsForAuthorizationGateOrUnknownAsync(token, RightSet, right ?? renewalId, ct).ConfigureAwait(false) is not { } held)
            return await NotChecked(RightsNotAnsweredCode).ConfigureAwait(false);
        return right is { } rightId && (held & needed) == needed
            ? (new Caller(renewalId, rightId, person, token), null)
            : (null, NotFound);
    }

    /// <summary>The one answer for a renewal that is not there and for one the caller may not use.</summary>
    private static Refusal NotFound { get; } = new(StatusCodes.Status404NotFound, IpErrorCodes.RecordNotFound, "The renewal was not found, or you may not use it.");

    /// <summary>The same answer after the same question: the rights are asked of an id that is no right, on the gate's own schedule.</summary>
    private async Task<Refusal> NotThereAsync(Guid renewalId, string? token, CancellationToken ct)
    {
        await _callerAccess.GetCallerRightsForAuthorizationGateOrUnknownAsync(token, RightSet, renewalId, ct).ConfigureAwait(false);
        return NotFound;
    }

    /// <summary>The rights of <paramref name="person"/> on the renewal rows, with every column that these routes use.</summary>
    private IpRenewalReadRights RenewalRightsOf(Guid person) =>
        new(person, _callerAccess, _entities, IpRenewalDecisionWriter.PersonCloseRowColumns, _logger, Tag);

    /// <summary>The refusal of a caller without the rights on the right's renewal rows, asked before anything of a row is used; null when they hold them.</summary>
    /// <param name="changesRow">The route changes the renewal, or opens only for a caller who could: Write on it is needed too.</param>
    /// <param name="unansweredIsNotFound">Rows that could not be read are the same refusal and no fault; the log keeps the code.</param>
    private async Task<Refusal?> RenewalsRefusalAsync(Caller caller, bool changesRow, CancellationToken ct, bool unansweredIsNotFound = false)
    {
        try
        {
            if (await RenewalRightsOf(caller.Person).HeldAsync(caller.RightId, changesRow ? caller.RenewalId : null, ct).ConfigureAwait(false))
                return null;
        }
        catch (Exception ex) when (unansweredIsNotFound && (ex is not OperationCanceledException || !ct.IsCancellationRequested))
        {
            _logger.LogError("{Tag} access not checked | RenewalId: {RenewalId} | Code: {Code} | Exception: {ExceptionType}",
                Tag, caller.RenewalId, RightsNotAnsweredCode, ex.GetType().Name);
        }

        return await NotThereAsync(caller.RenewalId, caller.Token, ct).ConfigureAwait(false);
    }

    private static Refusal NotAvailable() => new(StatusCodes.Status503ServiceUnavailable, IpErrorCodes.RenewalCloseNotAvailable,
        $"This is not available here now, {NotChanged}");

    // =====================================================================================
    // W5's codes, in words for the person
    // =====================================================================================

    /// <summary>What the person is told for a code of W5, from its look at the row or from its result. A code this does not know is a failed check.</summary>
    internal static Refusal RefusalOf(string code) => code switch
    {
        IpRenewalDecisionRules.ChangedCode => Changed,
        IpRenewalDecisionRules.WriteNotHeldCode => NotFound,
        IpRenewalDecisionRules.NotFoundCode => new(StatusCodes.Status409Conflict, IpErrorCodes.RenewalPeriodNotOpen,
            $"The right is closed or not active, or this renewal is not one that is changed by hand, {NotChanged} {MakeActiveFirst}"),
        IpRenewalDecisionRules.DecisionClosedCode => new(StatusCodes.Status409Conflict, IpErrorCodes.RenewalPeriodNotOpen,
            $"This period is not open, {NotChanged}"),
        IpRenewalDecisionRules.BusyCode or IpRenewalDecisionRules.LeaseLostCode => new(StatusCodes.Status503ServiceUnavailable, code,
            $"Another change to the renewals of this right is running, {NotChanged} Wait a moment. Send the same request again to finish it."),
        IpRenewalPeriodRules.ReinstatementUnavailableCode => new(StatusCodes.Status503ServiceUnavailable, code,
            $"Whether this right was reinstated could not be checked, {NotChanged} Try again in a few minutes."),
        IpRenewalPeriodRules.ReinstatementNotTrustedCode => new(StatusCodes.Status409Conflict, code,
            $"The record of this right's reinstatement cannot be used, {NotChanged} Ask an administrator to look at it."),
        IpRenewalPeriodRules.HistoryUnreadableCode => new(StatusCodes.Status409Conflict, code,
            $"The renewals of this right do not fit together, {NotChanged} Ask an administrator to look at them."),
        IpRenewalDecisionRules.DecisionRecordInvalidCode => new(StatusCodes.Status409Conflict, code,
            $"The Decision Record of this change cannot be used, {NotChanged} Ask an administrator to look at it."),
        IpRenewalDecisionRules.DatesDoNotFitCode => new(StatusCodes.Status409Conflict, code,
            $"The dates of this renewal do not fit together, {NotChanged}"),
        IpRenewalDecisionRules.DecisionUnknownCode => new(StatusCodes.Status409Conflict, code,
            $"The decision on this period is not one that is known here, {NotChanged} Ask an administrator to look at it."),
        IpRenewalDecisionRules.RecordOfEarlierRowCode => new(StatusCodes.Status409Conflict, code,
            $"This renewal was deleted and created again in between, {NotChanged} Reload it and close it again."),
        IpRenewalDecisionRules.StatementNotInForceCode => MistakeNotStated,
        IpRenewalDecisionRules.StatementNotTrustedCode => MistakeNotTrusted,
        IpRenewalDecisionRules.StatementTrustedCode => StatementTrusted,
        IpRenewalDecisionRules.StatementAnswersDifferCode => new(StatusCodes.Status409Conflict, code,
            $"Two answers about the true outcome of this period do not agree, {NotChanged} Ask an administrator to look at them."),
        IpRenewalDecisionRules.LaterPeriodExistsCode => new(StatusCodes.Status409Conflict, IpErrorCodes.RenewalAbandonLaterPeriod,
            "This right has a later renewal period, so this one cannot be recorded as abandoned and the period was not changed. Its Task stays open."),
        IpRenewalDecisionRules.DecisionSameCode => new(StatusCodes.Status409Conflict, IpErrorCodes.RenewalDecisionSame,
            $"The period already has this decision, {NotChanged}"),
        IpRenewalDecisionRules.PaymentUnderWayCode => new(StatusCodes.Status409Conflict, IpErrorCodes.RenewalPaymentUnderWay,
            $"A payment for this period is under way, {NotChanged} This page cannot stop the payment."),
        IpRenewalDecisionRules.ReasonRequiredCode => ReasonRequired,
        IpRenewalDecisionRules.FamilyMissingCode => FamilyMissing,
        IpRenewalDecisionRules.MistakeStatedCode => AlreadyStated,
        IpRenewalDecisionRules.StatementsUnreadableCode => MistakeUnreadable,
        IpRenewalDecisionRules.PaidDateInFutureCode => CorrectionInvalid("The date the fee was paid cannot be in the future."),
        // The write was sent, or may have been, and nothing says how it ended.
        IpRenewalDecisionRules.UnavailableCode => NotConfirmed,
        _ => CheckFailed,
    };

    private static Refusal Changed { get; } = new(StatusCodes.Status409Conflict, IpErrorCodes.ChangeConflict,
        $"The renewal changed in between, {NotChanged} Reload it and try again.");

    private static Refusal FamilyMissing { get; } = new(StatusCodes.Status409Conflict, IpErrorCodes.FamilyMissing,
        "The family of this right could not be read or is missing.");

    private static Refusal NotConfirmed { get; } = new(StatusCodes.Status500InternalServerError, IpErrorCodes.RenewalCloseNotConfirmed,
        "The change could not be confirmed, so the period may already be changed. Send the same request again: it is never recorded twice.");

    private static Refusal CheckFailed { get; } = new(StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed,
        $"The change could not be checked or recorded, {NotChanged} Try again in a few minutes.");

    // =====================================================================================
    // Shared steps
    // =====================================================================================

    /// <summary>The refusal for a right that is not under exactly one family, so no change of its renewals can be recorded; null when it is. Asked only after the
    /// caller's rights on the right and on its renewals. A fault propagates: it is a retry.</summary>
    private async Task<Refusal?> FamilyRefusalAsync(Caller caller, CancellationToken ct) =>
        await _records.IsIpRightUnderOneFamilyAsync(caller.RightId, ct).ConfigureAwait(false) ? null : FamilyMissing;

    /// <summary>
    /// The answer of <paramref name="work"/>, as HTTP. A fault that reaches this comes from before the first write, or is a Decision Record that was certainly not
    /// written (<see cref="FromTheWriteOnAsync"/>). So the period was not changed.
    /// </summary>
    private async Task<IResult> AnswerAsync(Guid renewalId, string traceId, Func<Task<(IResult? Result, Refusal? Refusal)>> work, CancellationToken ct)
    {
        Refusal refusal;
        try
        {
            var answer = await work().ConfigureAwait(false);
            if (answer.Result is { } result)
                return result;
            refusal = answer.Refusal ?? CheckFailed;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // The fault itself is not logged: it may carry what was sent (ADR-015).
            _logger.LogError("{Tag} fault | RenewalId: {RenewalId} | Exception: {ExceptionType} | Reason: {Reason} | TraceId: {TraceId}",
                Tag, renewalId, ex.GetType().Name, (ex as DecisionRecordRefusedException)?.Reason ?? "none", traceId);
            refusal = ex is DecisionRecordRefusedException { Reason: DecisionRecordRefusalReason.SubjectUnfileable } ? FamilyMissing : CheckFailed;
        }

        _logger.LogWarning("{Tag} refused | RenewalId: {RenewalId} | Status: {Status} | Code: {Code} | TraceId: {TraceId}",
            Tag, renewalId, refusal.Status, refusal.Code, traceId);
        return IpKeyFieldChange.Problem(refusal.Status, refusal.Code, refusal.Detail, traceId);
    }

    /// <summary>
    /// The steps from the first write on. After a fault in them the change may be there, so the person hears that it is not confirmed, and to send the same request
    /// again. The one exception is a Decision Record that was refused before its create was sent, or by Dataverse for a missing privilege: that wrote nothing.
    /// </summary>
    private async Task<(IResult? Result, Refusal? Refusal)> FromTheWriteOnAsync(Guid renewalId, Func<Task<(IResult? Result, Refusal? Refusal)>> steps)
    {
        try
        {
            return await steps().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not DecisionRecordRefusedException refused || refused.Reason == DecisionRecordRefusalReason.CreateFailed)
        {
            _logger.LogError("{Tag} not confirmed | RenewalId: {RenewalId} | Exception: {ExceptionType} | Reason: {Reason}",
                Tag, renewalId, ex.GetType().Name, (ex as DecisionRecordRefusedException)?.Reason ?? "none");
            return (null, NotConfirmed);
        }
    }

    /// <summary>What an answer says of the Tasks after a change that is recorded, in its <c>followUp</c>; null: the engine has the change, so nothing is left to
    /// say. None of them promises that something follows without the person.</summary>
    internal static class FollowUps
    {
        /// <summary>A close of a period that the engine never planned: there was no Task to close, and a repeat changes nothing.</summary>
        internal const string NeverPlanned = "never_planned";

        /// <summary>A close of a period that the engine reads as ended without payment: it closes no Task, and a repeat changes nothing.</summary>
        internal const string EndedNotPaid = "ended_not_paid";

        /// <summary>The engine did not take the change, so the Tasks were not updated yet. The same request again raises again.</summary>
        internal const string NotTaken = "not_taken";

        /// <summary>The change is recorded, and nothing was raised because a check before that could not be made.</summary>
        internal const string NotConfirmed = "not_confirmed";

        /// <summary>The engine's renewals are switched off, so no Task and no next period was planned. A repeat changes nothing while they are.</summary>
        internal const string SwitchedOff = "switched_off";

        /// <summary>The engine took the change, and the Task for it is already closed: a person checks whether something still needs to be done.</summary>
        internal const string TaskClosed = "task_closed";

        /// <summary>The engine made the Task and assigned it to nobody.</summary>
        internal const string Unassigned = "unassigned";

        /// <summary>A period that is no longer abandoned: its missing Tasks come with the next daily check.</summary>
        internal const string MissingTasksDailyCheck = "missing_tasks_daily_check";

        /// <summary>A period that was abandoned: its open Tasks stay open, and a person cancels them.</summary>
        internal const string OpenTasksStayOpen = "open_tasks_stay_open";
    }

    /// <summary>What an answer says after a raise. A code that is not known is never read as finished.</summary>
    private static string? FollowUpOf(IpRaiseOutcome outcome) =>
        IpPeriodCloseRaise.IsSwitchedOff(outcome) ? FollowUps.SwitchedOff
        : IpPeriodCloseRaise.IsFinished(outcome) ? null
        : !IpPeriodCloseRaise.IsTaken(outcome) ? FollowUps.NotTaken
        : outcome.Code == IpPeriodCloseRaise.TaskClosedCode ? FollowUps.TaskClosed
        : outcome.IsUnassigned ? FollowUps.Unassigned
        : FollowUps.NotTaken;

    /// <summary>Whether W5 stopped before it looked at the row. Of a repeat that says nothing: the first request may have changed the period.</summary>
    private static bool SaysNothingOfARepeat(string code) => code is IpRenewalDecisionRules.BusyCode or IpRenewalDecisionRules.LeaseLostCode;

    /// <summary>
    /// The properties of a JSON object, by name: each of <paramref name="required"/> once, each of <paramref name="optional"/> at most once, and no other. Else
    /// what is wrong, in words for the person.
    /// </summary>
    private static (IReadOnlyDictionary<string, JsonElement>? Values, string? Problem) PropertiesOf(JsonElement body, string[] required, string[]? optional = null)
    {
        if (body.ValueKind != JsonValueKind.Object)
            return (null, "The request must be a JSON object.");
        var values = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var property in body.EnumerateObject())
        {
            if (!required.Contains(property.Name, StringComparer.Ordinal) && optional?.Contains(property.Name, StringComparer.Ordinal) != true)
                return (null, "The request has a property that is not part of it.");
            if (!values.TryAdd(property.Name, property.Value))
                return (null, $"'{property.Name}' is named twice.");
        }

        return required.FirstOrDefault(name => !values.ContainsKey(name)) is { } missing ? (null, $"'{missing}' is required.") : (values, null);
    }

    private static string? TextOf(JsonElement value) => value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>The row version as the person saw it: digits, as Dataverse writes it. Null for anything else.</summary>
    private static string? RowVersionOf(JsonElement value) =>
        long.TryParse(TextOf(value), NumberStyles.None, CultureInfo.InvariantCulture, out var version) ? version.ToString(CultureInfo.InvariantCulture) : null;

    /// <summary>The reason without the space around it, as its record keeps it; null when it is empty or too long.</summary>
    private static string? ReasonOf(JsonElement value) =>
        TextOf(value)?.Trim() is { Length: > 0 and <= IpRenewalDecisionInput.ReasonMaxLength } reason ? reason : null;

    private static Refusal ReasonRequired { get; } = new(StatusCodes.Status400BadRequest, IpErrorCodes.RenewalCloseReasonRequired,
        $"Give a reason of 1 to {IpRenewalDecisionInput.ReasonMaxLength} characters.");

    private static string? Text(DateOnly? date) => date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
