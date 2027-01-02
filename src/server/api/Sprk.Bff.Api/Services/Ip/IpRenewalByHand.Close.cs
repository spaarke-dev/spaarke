using System.Text.Json;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Ip.Engine;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Signals;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>
/// spaarke-ip-module-r1, close a renewal period by hand (slice S5): a person closes an open period as paid by another channel or as not payable, and what the
/// form shows before that.
/// </summary>
internal sealed partial class IpRenewalByHand
{
    /// <summary>One answer a person can give, and whether it can be given here now.</summary>
    internal sealed record AnswerOption(string Outcome, bool Available);

    /// <summary>What stands in the way, as the change itself would answer it.</summary>
    internal sealed record PreviewRefusal(string Code, string Detail);

    /// <summary>What the form shows before a period is closed. <paramref name="Refusal"/> null: it can be closed now.</summary>
    /// <param name="ClosesOpenTasks">The period's open Tasks are closed with it.</param>
    /// <param name="PaymentNotice"><see cref="PaymentIsUnderWay"/> while a payment of the period is under way, or null.</param>
    internal sealed record PeriodClosePreview(
        int Period, string? DueDate, string? LastPayableDate, string Outcome, string RowVersion, IReadOnlyList<AnswerOption> Answers, PreviewRefusal? Refusal,
        bool ClosesOpenTasks, string? PaymentNotice);

    /// <summary>The period is closed.</summary>
    /// <param name="AlreadyRecorded">This same request had closed it before.</param>
    /// <param name="FollowUp">One of <see cref="FollowUps"/>, or null.</param>
    /// <param name="PaymentNotice"><see cref="PaymentWasUnderWay"/> when the close's record names a payment that was under way, or null.</param>
    internal sealed record PeriodClosed(Guid RenewalId, string Outcome, bool AlreadyRecorded, string? FollowUp, string? PaymentNotice)
    {
        /// <summary>Whether <paramref name="FollowUp"/> says something. The name is the contract's and promises nothing.</summary>
        public bool FollowsWithDailyCheck => FollowUp is not null;
    }

    /// <summary>What the preview says of a payment that is under way (<see cref="IpRenewalDecisionRules.PaymentStepOf"/>).</summary>
    internal const string PaymentIsUnderWay = "A payment for this period is under way. Closing the period does not stop that payment.";

    /// <summary>What the answer says of it when the period is closed.</summary>
    internal const string PaymentWasUnderWay = "A payment for this period was under way. Closing the period did not stop it.";

    private sealed record CloseRequest(string Outcome, string Reason, string RowVersion);

    private static (CloseRequest? Request, Refusal? Refusal) ParseClose(JsonElement body)
    {
        (CloseRequest?, Refusal?) No(string problem) => (null, new Refusal(StatusCodes.Status400BadRequest, IpErrorCodes.RenewalCloseInvalid, problem));

        var (values, problem) = PropertiesOf(body, ["outcome", "reason", "rowVersion"]);
        if (values is null)
            return No(problem!);
        if (TextOf(values["outcome"]) is not { } outcome || !IpRenewalDecisionKey.PersonCloseOutcomes.Contains(outcome, StringComparer.Ordinal))
            return No("'outcome' must be PAID_OTHER_CHANNEL or NOT_PAYABLE.");
        if (RowVersionOf(values["rowVersion"]) is not { } version)
            return No("'rowVersion' must be the version that was shown.");
        return ReasonOf(values["reason"]) is { } reason ? (new CloseRequest(outcome, reason, version), null) : (null, ReasonRequired);
    }

    /// <summary>What the form shows about period <paramref name="renewalId"/> before it is closed. Writes nothing.</summary>
    internal Task<IResult> PreviewCloseAsync(Guid renewalId, string? callerToken, string traceId, CancellationToken ct) => AnswerAsync(renewalId, traceId, async () =>
    {
        var (caller, notHeld) = await CallerOfAsync(renewalId, callerToken, writes: false, ct).ConfigureAwait(false);
        if (caller is null)
            return (null, notHeld);

        var answers = new List<AnswerOption>();
        foreach (var outcome in IpRenewalDecisionKey.PersonCloseOutcomes)
            answers.Add(new AnswerOption(outcome, await _availability.IsAvailableAsync(IpRenewalCloseRoute.Close, outcome, ct).ConfigureAwait(false)));
        if (!answers.Any(a => a.Available))
            return (null, NotAvailable());
        if (await RenewalsRefusalAsync(caller, changesRow: true, ct).ConfigureAwait(false) is { } notReadable)
            return (null, notReadable);

        var look = await _decisions.LookAsync(renewalId, caller.RightId, ct).ConfigureAwait(false);
        if (look is not { Problem: null, Row: { RowVersion: { } version } row })
            return (null, RefusalOf(look.Problem ?? string.Empty));
        var refusal = NotClosableAtAll(row) ?? (IsClosedByHand(row) ? AlreadyClosed : null) ?? await NotOpenNowAsync(look, caller, ct).ConfigureAwait(false);
        if (refusal is { Status: >= StatusCodes.Status500InternalServerError })
            return (null, refusal);
        return (Results.Ok(new PeriodClosePreview(
            look.Period, Text(row.DueDate), Text(row.GraceEnd ?? row.DueDate), IpRenewalDecisionKey.OutcomeText(row.Outcome), version, answers,
            refusal is null ? null : new PreviewRefusal(refusal.Code, refusal.Detail), ClosesOpenTasks: true,
            IpRenewalDecisionRules.PaymentStepOf(row) is null ? null : PaymentIsUnderWay)), null);
    }, ct);

    /// <summary>Closes period <paramref name="renewalId"/> with the answer in <paramref name="body"/>, in the order of the type's remarks.</summary>
    internal Task<IResult> CloseAsync(Guid renewalId, JsonElement body, string? callerToken, string traceId, CancellationToken ct) => AnswerAsync(renewalId, traceId, async () =>
    {
        var (request, invalid) = ParseClose(body);
        if (request is null)
            return (null, invalid);
        var (caller, notHeld) = await CallerOfAsync(renewalId, callerToken, writes: true, ct).ConfigureAwait(false);
        if (caller is null)
            return (null, notHeld);
        if (!await _availability.IsAvailableAsync(IpRenewalCloseRoute.Close, request.Outcome, ct).ConfigureAwait(false))
            return (null, NotAvailable());
        if (await RenewalsRefusalAsync(caller, changesRow: true, ct).ConfigureAwait(false) is { } notReadable)
            return (null, notReadable);

        var look = await _decisions.LookAsync(renewalId, caller.RightId, ct).ConfigureAwait(false);
        if (look is not { Problem: null, Row: { CreatedOn: { } createdOn } row })
            return (null, RefusalOf(look.Problem ?? string.Empty));
        if (NotClosableAtAll(row) is { } never)
            return (null, never);

        // This request again, after it closed the period: nothing is recorded, and the engine is told again (CloseRecordedAsync).
        if (IsClosedByHand(row))
        {
            return await CloseOfAsync(row, caller, request, ct).ConfigureAwait(false) is { } earlier
                ? await FromTheWriteOnAsync(renewalId, () => CloseRecordedAsync(earlier, request, repeat: true)).ConfigureAwait(false)
                : (null, AlreadyClosed);
        }

        if (request.RowVersion != row.RowVersion)
            return (null, Changed);
        if (await NotOpenNowAsync(look, caller, ct).ConfigureAwait(false) is { } notOpen)
            return (null, notOpen);

        var (priorActor, priorDecidedBy) = IpRenewalDecisionRules.DecidedBefore(row);
        var facts = new IpPeriodCloseFacts(
            renewalId, caller.RightId, DesignItemId: null, look.Period, IpRenewalDecisionKey.ToStoredSecond(createdOn),
            IpRenewalDecisionKey.OutcomeText(row.Outcome), IpRenewalDecisionKey.PriorText(row.Decision), row.DecidedOn, row.DueDate!.Value,
            row.GraceEnd ?? row.DueDate.Value, request.Outcome, caller.Person, IpPeriodCloseRecords.HashOf(request.Reason))
        { PriorPaymentStep = IpRenewalDecisionRules.PaymentStepOf(row), PriorActor = priorActor, PriorDecidedBy = priorDecidedBy };
        return await FromTheWriteOnAsync(renewalId, async () =>
        {
            await _records.WriteIpPeriodCloseAsync(facts, request.Reason, _reinstatements.NewIdentities(), CancellationToken.None).ConfigureAwait(false);
            return await CloseRecordedAsync(facts, request, repeat: false).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }, ct);

    /// <summary>Steps (6) and (7): W5 writes the row with the close that <paramref name="facts"/> record, or says that it already holds it; then the raise. A
    /// close that was there already is raised again only when it is certain that nobody stated it as a mistake since.</summary>
    private async Task<(IResult? Result, Refusal? Refusal)> CloseRecordedAsync(IpPeriodCloseFacts facts, CloseRequest request, bool repeat)
    {
        var written = await _decisions.RecordPersonCloseAsync(
            IpRenewalDecisionInput.ForPersonClose(facts.RenewalId, request.Outcome, facts.RecordId, request.RowVersion),
            token => RenewalRightsOf(facts.ClosedBy).MayWriteAsync(facts.RenewalId, token), CancellationToken.None).ConfigureAwait(false);
        if (written.Outcome is not (IpRenewalWriteOutcome.Written or IpRenewalWriteOutcome.AlreadyWritten))
            return (null, repeat && SaysNothingOfARepeat(written.Code) ? NotConfirmed : RefusalOf(written.Code));

        var alreadyRecorded = repeat || written.Outcome == IpRenewalWriteOutcome.AlreadyWritten;
        // From the record, also for a repeat: the row names no payment any more.
        var paymentNotice = facts.PriorPaymentStep is null ? null : PaymentWasUnderWay;
        (IResult?, Refusal?) Closed(string? followUp) => (Results.Ok(new PeriodClosed(facts.RenewalId, facts.Outcome, alreadyRecorded, followUp, paymentNotice)), null);
        if (alreadyRecorded)
        {
            // The caller whose close this is: CloseAsync confirmed their rights and made or matched these facts. Nothing is asked as them here, so there is no token.
            var closedBy = new Caller(facts.RenewalId, facts.RightId, facts.ClosedBy, Token: null);
            var statementId = new IpMistakeStatementFacts(
                facts.RenewalId, facts.RightId, facts.DesignItemId, facts.PeriodNumber, facts.RowCreatedOn, facts.Outcome, facts.DecidedOnToWrite).RecordId;
            if (await RaisesAgainAsync(closedBy, facts.RecordId, statementId).ConfigureAwait(false) is { Raises: false } not)
                return Closed(not.FollowUp);
        }

        var raised = await IpPeriodCloseRaise.AfterCloseAsync(() => _gateway, facts, _time.GetUtcNow(), _logger).ConfigureAwait(false);
        return Closed(IpPeriodCloseRaise.IsPeriodNeverRaised(raised) ? FollowUps.NeverPlanned
            : IpPeriodCloseRaise.IsPeriodEndedNotPaid(raised) ? FollowUps.EndedNotPaid
            : FollowUpOf(raised));
    }

    /// <summary>
    /// Whether an outcome that the row held before this request, by the record <paramref name="recordId"/>, is raised again: only when it is certain that nobody
    /// stated since that the period was closed by mistake. Else nothing is raised, with what the answer says of the Tasks.
    /// </summary>
    /// <param name="caller">Whose change it is; their rights are confirmed.</param>
    /// <param name="recordId">The change's own record, for the log.</param>
    /// <param name="statementId">The id of a statement about the row as that record wrote it; null when a person cannot state one about it.</param>
    private async Task<(bool Raises, string? FollowUp)> RaisesAgainAsync(Caller caller, Guid recordId, Guid? statementId)
    {
        if (await StatementsAsync(caller, CancellationToken.None).ConfigureAwait(false) is not { } statements)
            return (false, FollowUps.NotConfirmed);
        if (!statements.InForce.Any(s => s.RenewalId == caller.RenewalId || s.StatementId == statementId))
            return (true, null);
        _logger.LogInformation("{Tag} not raised again, a mistake is stated | RenewalId: {RenewalId} | RecordId: {RecordId}", Tag, caller.RenewalId, recordId);
        return (false, null);
    }

    /// <summary>What no version of the row changes: a design item's renewal, and one without a due date.</summary>
    private static Refusal? NotClosableAtAll(IpRenewalDecisionRow row) =>
        row.DesignItemId is not null
            ? new(StatusCodes.Status409Conflict, IpErrorCodes.RenewalCloseDesignItem, $"The renewal of a design item is not closed by hand, {NotChanged}")
            : NoDueDate(row);

    private static Refusal? NoDueDate(IpRenewalDecisionRow row) => row.DueDate is not null ? null
        : new(StatusCodes.Status409Conflict, IpErrorCodes.RenewalCloseNoDueDate, $"This renewal has no due date yet, {NotChanged}");

    /// <summary>Whether the row holds one of the two outcomes that a person closes a period with.</summary>
    private static bool IsClosedByHand(IpRenewalDecisionRow row) => IpRenewalDecisionKey.PersonCloseOutcomes.Contains(IpRenewalDecisionKey.OutcomeText(row.Outcome));

    private static Refusal AlreadyClosed { get; } = new(StatusCodes.Status409Conflict, IpErrorCodes.RenewalAlreadyClosed,
        $"This period is already closed, {NotChanged} Reload it to see how.");

    /// <summary>Why the period cannot be closed now: W5's own rules, then the right's family, then a Task of it that somebody is closing. Null when nothing stands
    /// in the way.</summary>
    private async Task<Refusal?> NotOpenNowAsync(IpRenewalLook look, Caller caller, CancellationToken ct) =>
        await _decisions.PersonCloseProblemAsync(look, caller.RightId, ct).ConfigureAwait(false) is { } problem
            ? RefusalOf(problem)
            : await FamilyRefusalAsync(caller, ct).ConfigureAwait(false) ?? await TaskBeingClosedAsync(caller, look.Period, ct).ConfigureAwait(false);

    /// <summary>
    /// A Task of the period that somebody is closing now. Its name and the person are shown only when it is certain that THIS caller may read the Task; the log
    /// has its id. An answer that cannot be told is a retry, never "none".
    /// </summary>
    private async Task<Refusal?> TaskBeingClosedAsync(Caller caller, int period, CancellationToken ct)
    {
        IpRenewalCloseInProgressAnswer? answer = null;
        try
        {
            answer = await _inProgress.ReadAsync(caller.RenewalId, caller.RightId, period, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogError("{Tag} close in progress not read | RenewalId: {RenewalId} | Exception: {ExceptionType}", Tag, caller.RenewalId, ex.GetType().Name);
        }

        if (answer is IpRenewalCloseInProgressAnswer.None)
            return null;
        if (answer is not IpRenewalCloseInProgressAnswer.InProgress running)
        {
            return new(StatusCodes.Status503ServiceUnavailable, IpErrorCodes.RenewalTasksUnreadable,
                $"Whether a Task of this period is being closed could not be read, {NotChanged} Try again in a few minutes.");
        }

        _logger.LogInformation("{Tag} a Task of the period is being closed | RenewalId: {RenewalId} | TaskId: {TaskId}", Tag, caller.RenewalId, running.TaskId);
        var mayRead = await _callerAccess.GetCallerRightsForAuthorizationGateOrUnknownAsync(caller.Token, EventSet, running.TaskId, ct).ConfigureAwait(false)
            is { } rights && rights.HasFlag(AccessRights.Read);
        if (!mayRead)
        {
            return new(StatusCodes.Status409Conflict, IpErrorCodes.RenewalTaskCloseInProgress,
                "A close of this period was started and is not finished. Try again later.");
        }

        var by = await NameOfAsync(running.PersonId, ct).ConfigureAwait(false) is { } name ? $" by {name}" : string.Empty;
        return new(StatusCodes.Status409Conflict, IpErrorCodes.RenewalTaskCloseInProgress,
            $"The close of the Task '{running.TaskName}' was started{by} on {running.Since.UtcDateTime:yyyy-MM-dd} and is not finished, {NotChanged} Finish closing that Task first.");
    }

    /// <summary>A person's name for a caller who may read what that person is doing; null when it cannot be read.</summary>
    private async Task<string?> NameOfAsync(Guid person, CancellationToken ct)
    {
        try
        {
            var query = new QueryExpression("systemuser") { ColumnSet = new ColumnSet("fullname"), TopCount = 1 };
            query.Criteria.AddCondition("systemuserid", ConditionOperator.Equal, person);
            var name = (await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false))?.Entities.FirstOrDefault()?.GetAttributeValue<string>("fullname");
            return string.IsNullOrWhiteSpace(name) ? null : name;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("{Tag} name not read | PersonId: {PersonId} | Exception: {ExceptionType}", Tag, person, ex.GetType().Name);
            return null;
        }
    }

    /// <summary>
    /// The close this same person made of this very row with the same answer and the same reason, which the row holds now; null when there is none. What the row
    /// held before is only in the record, so the record is looked for and not computed. A record that cannot be checked is a fault.
    /// </summary>
    private async Task<IpPeriodCloseFacts?> CloseOfAsync(IpRenewalDecisionRow row, Caller caller, CloseRequest request, CancellationToken ct)
    {
        var identities = _reinstatements.NewIdentities();
        var writer = await identities.OntologyWriterAsync(ct).ConfigureAwait(false) ?? throw new InvalidOperationException("The record writer's identity is not known.");
        var answer = await _entities.RetrieveMultipleAsync(IpPeriodCloseRecords.QueryOf([caller.RightId], writer), ct).ConfigureAwait(false);
        if (answer is null or { MoreRecords: true })
            throw new InvalidOperationException("The Decision Records were not answered, or not all of them.");

        var reason = IpPeriodCloseRecords.HashOf(request.Reason);
        foreach (var record in answer.Entities)
        {
            if (IpPeriodCloseRecords.StatedFactsOf(record) is not IpPeriodCloseFacts stated || stated.RenewalId != caller.RenewalId || stated.Outcome != request.Outcome
                || stated.ReasonHash != reason || !IpRenewalDecisionRules.IsOfThisRow(stated.RowCreatedOn, row) || !IpRenewalDecisionRules.HoldsRecord(row, stated, caller.Person))
            {
                continue;
            }

            switch (await IpPeriodCloseRecords.CheckAsync(record, caller.RightId, identities, ct).ConfigureAwait(false))
            {
                case IpPeriodRecordTrust.Trusted:
                    return stated;
                case IpPeriodRecordTrust.Unavailable:
                    throw new InvalidOperationException("The Decision Record cannot be checked now.");
            }
        }

        return null;
    }
}
