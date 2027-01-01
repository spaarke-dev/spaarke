using System.Text.Json;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ip.Renewals;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>
/// spaarke-ip-module-r1: a user may change the decision on a renewal period until it is paid or the right has lapsed. The change, and what the form shows before
/// it.
/// </summary>
/// <remarks>
/// <para><b>The same order as the other routes</b>, with these differences. Write is asked for the preview too. A check of the caller that was not answered gives the
/// answer of a renewal that is not there. W5 writes the Decision Record itself, under the right's lease and after it asked the caller's rights there, and asks them
/// once more before the row. Nothing is raised.</para>
/// <para><b>After a write whose end is not clear</b> the row is read again, also after a conflict, which can be this request's own write
/// (<see cref="LookAgainAsync"/>). The same request sent again finds the change on the row, or the record that it wrote.</para>
/// </remarks>
internal sealed partial class IpRenewalByHand
{
    private const string FamilySet = "sprk_ipfamilies";

    /// <summary>One decision a person can choose now. <paramref name="Refusal"/>: what the change itself would answer; null when it would be stored.</summary>
    /// <param name="ReasonRequired">A reason must be given for it.</param>
    /// <param name="FollowUp">What the answer of the change would say: one of <see cref="FollowUps"/>, or null.</param>
    internal sealed record DecisionOption(string Decision, bool ReasonRequired, string? FollowUp, PreviewRefusal? Refusal);

    /// <summary>What the form shows before a decision is changed. <paramref name="Refusal"/>: why no decision can be made now; null when one can.</summary>
    /// <param name="DecidedBy"><see cref="IpRenewalDecisionKey.ActorPerson"/> or <see cref="IpRenewalDecisionKey.ActorInstruction"/>; null without a decision.</param>
    /// <param name="InstructionNotice"><see cref="InstructionSaysDoNotRenew"/>, or null.</param>
    /// <param name="Answers">Every decision but the one that the period has by a person.</param>
    internal sealed record PeriodDecisionPreview(
        int Period, string? DueDate, string? LastPayableDate, string Decision, string? DecidedBy, string Outcome, string RowVersion, bool PaymentUnderWay,
        string? InstructionNotice, IReadOnlyList<DecisionOption> Answers, PreviewRefusal? Refusal);

    /// <summary>The decision is changed.</summary>
    /// <param name="AlreadyRecorded">This same request had changed it before.</param>
    /// <param name="FollowUp">One of <see cref="FollowUps"/>, or null.</param>
    internal sealed record DecisionChanged(Guid RenewalId, string Decision, bool AlreadyRecorded, string? FollowUp);

    /// <summary>What the preview calls a period without a decision.</summary>
    internal const string UndecidedText = "UNDECIDED";

    internal const string InstructionSaysDoNotRenew = "The instruction says do not renew. Your decision applies to this period only.";

    private static Refusal PeriodChanged { get; } = new(StatusCodes.Status409Conflict, IpErrorCodes.ChangeConflict,
        "The period was changed in the meantime. Reload it to see its decision.");

    private static Refusal DecisionNotChanged { get; } = new(StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed,
        "The decision was not changed. Try again in a few minutes.");

    private sealed record DecisionRequest(string Decision, string? Reason, string RowVersion);

    private static (DecisionRequest? Request, Refusal? Refusal) ParseDecision(JsonElement body)
    {
        (DecisionRequest?, Refusal?) No(string problem) => (null, new Refusal(StatusCodes.Status400BadRequest, IpErrorCodes.RenewalCloseInvalid, problem));

        var (values, problem) = PropertiesOf(body, ["decision", "rowVersion"], ["reason"]);
        if (values is null)
            return No(problem!);
        if (TextOf(values["decision"]) is not { } decision || !IpRenewalDecisionKey.UserDecisions.Contains(decision, StringComparer.Ordinal))
            return No("'decision' must be PAY, HOLD or ABANDON.");
        if (RowVersionOf(values["rowVersion"]) is not { } version)
            return No("'rowVersion' must be the version that was shown.");

        // No reason: the property is absent, null, or a text with nothing in it.
        var given = values.TryGetValue("reason", out var stated) && stated.ValueKind != JsonValueKind.Null && TextOf(stated)?.Trim() != string.Empty;
        var reason = given ? ReasonOf(stated) : null;
        return reason is null && (given || decision == IpRenewalDecisionKey.Abandon)
            ? (null, ReasonRequired)
            : (new DecisionRequest(decision, reason, version), null);
    }

    /// <summary>What the form shows about the decision on period <paramref name="renewalId"/> before it is changed. Writes nothing.</summary>
    internal Task<IResult> PreviewDecisionAsync(Guid renewalId, string? callerToken, string traceId, CancellationToken ct) => AnswerAsync(renewalId, traceId, async () =>
    {
        var (caller, notHeld) = await CallerOfAsync(renewalId, callerToken, writes: true, ct, unansweredIsNotFound: true).ConfigureAwait(false);
        if (caller is null)
            return (null, notHeld);
        if (!await _availability.IsAvailableAsync(IpRenewalCloseRoute.ChangeDecision, outcome: null, ct).ConfigureAwait(false))
            return (null, NotAvailable());
        if (await RenewalsRefusalAsync(caller, changesRow: true, ct, unansweredIsNotFound: true).ConfigureAwait(false) is { } notReadable)
            return (null, notReadable);

        var look = await _decisions.LookAsync(renewalId, caller.RightId, ct).ConfigureAwait(false);
        if (look is not { Problem: null, Row: { RowVersion: { } version } row })
            return (null, DecisionRefusalOf(look.Problem ?? string.Empty));

        var ofThePeriod = NotDecidable(look);
        IpDecisionChangeGround? ground = null;
        Refusal? inTheWay = null;
        if (ofThePeriod is null)
        {
            ground = await _decisions.DecisionChangeGroundAsync(look, caller.RightId, ct).ConfigureAwait(false);
            ofThePeriod = ground.PeriodProblem is { } problem ? DecisionRefusalOf(problem)
                : inTheWay = await FamilyRefusalAsync(caller, ct).ConfigureAwait(false) ?? await TaskBeingClosedAsync(caller, look.Period, ct).ConfigureAwait(false);
        }

        if (ofThePeriod is { Status: >= StatusCodes.Status500InternalServerError })
            return (null, ofThePeriod);

        // Each answer with what the change would say of it. A reason that is missing is the form's to ask for.
        PreviewRefusal? Of(string decision) => ShownOf(ground is null ? ofThePeriod
            : ground.ProblemOf(decision, reason: null) is { } problem and not IpRenewalDecisionRules.ReasonRequiredCode ? DecisionRefusalOf(problem, ground)
            : inTheWay);

        var decision = IpRenewalDecisionKey.PriorText(row.Decision);
        var decidedBy = IpRenewalDecisionRules.ActorTextOf(row);
        var abandoned = IpRenewalDecisionRules.IsAbandoned(row);
        string[] choices = [IpRenewalDecisionKey.Pay, IpRenewalDecisionKey.Hold, IpRenewalDecisionKey.Abandon];
        var answers = choices
            .Where(d => d != decision || decidedBy != IpRenewalDecisionKey.ActorPerson)
            .Select(d => new DecisionOption(d, abandoned || d == IpRenewalDecisionKey.Abandon, DecisionFollowUpOf(abandoned, d), Of(d)))
            .ToList();
        return (Results.Ok(new PeriodDecisionPreview(
            look.Period, Text(row.DueDate), Text(row.GraceEnd ?? row.DueDate), decision == IpRenewalDecisionKey.PriorText(null) ? UndecidedText : decision, decidedBy,
            IpRenewalDecisionKey.OutcomeText(row.Outcome), version, IpRenewalDecisionRules.PaymentStepOf(row) is not null,
            await InstructionNoticeAsync(caller, look, ct).ConfigureAwait(false), answers, ShownOf(ofThePeriod))), null);
    }, ct);

    /// <summary>Changes the decision on period <paramref name="renewalId"/> to the one in <paramref name="body"/>, in the order of the type's remarks.</summary>
    internal Task<IResult> ChangeDecisionAsync(Guid renewalId, JsonElement body, string? callerToken, string traceId, CancellationToken ct) => AnswerAsync(renewalId, traceId, async () =>
    {
        var (request, invalid) = ParseDecision(body);
        if (request is null)
            return (null, invalid);
        var (caller, notHeld) = await CallerOfAsync(renewalId, callerToken, writes: true, ct, unansweredIsNotFound: true).ConfigureAwait(false);
        if (caller is null)
            return (null, notHeld);
        if (!await _availability.IsAvailableAsync(IpRenewalCloseRoute.ChangeDecision, outcome: null, ct).ConfigureAwait(false))
            return (null, NotAvailable());
        if (await RenewalsRefusalAsync(caller, changesRow: true, ct, unansweredIsNotFound: true).ConfigureAwait(false) is { } notReadable)
            return (null, notReadable);

        var look = await _decisions.LookAsync(renewalId, caller.RightId, ct).ConfigureAwait(false);
        if (look is not { Problem: null, Row: { } row })
            return (null, DecisionRefusalOf(look.Problem ?? string.Empty));
        if (NotDecidable(look) is { } never)
            return (null, never);

        // This request again, after it changed the decision: nothing is recorded. A record that cannot be checked says nothing of whether it did.
        if (HoldsChange(row, caller, request))
        {
            var (earlier, unclear) = await FromTheWriteOnAsync(renewalId, async () =>
            {
                var made = await ChangeOfAsync(row, caller, request).ConfigureAwait(false);
                return (made is null ? null : Results.Ok(AsRecorded(made)), null);
            }).ConfigureAwait(false);
            if (earlier is not null || unclear is not null)
                return (earlier, unclear);
        }

        if (request.RowVersion != row.RowVersion)
            return (null, PeriodChanged);
        var ground = await _decisions.DecisionChangeGroundAsync(look, caller.RightId, ct).ConfigureAwait(false);
        if (ground.ProblemOf(request.Decision, request.Reason) is { } problem)
            return (null, DecisionRefusalOf(problem, ground));
        if ((await FamilyRefusalAsync(caller, ct).ConfigureAwait(false) ?? await TaskBeingClosedAsync(caller, look.Period, ct).ConfigureAwait(false)) is { } inTheWay)
            return (null, inTheWay);

        return await FromTheWriteOnAsync(renewalId, () => WriteChangeAsync(caller, request, IpRenewalDecisionRules.IsAbandoned(row))).ConfigureAwait(false);
    }, ct);

    /// <summary>Steps (5) and (6): W5 has the change recorded and writes the row with it. When its answer does not say how that ended, the row does.</summary>
    private async Task<(IResult? Result, Refusal? Refusal)> WriteChangeAsync(Caller caller, DecisionRequest request, bool wasAbandoned)
    {
        var written = await _decisions.RecordDecisionChangeAsync(
            IpRenewalDecisionInput.ForDecisionChange(caller.RenewalId, request.Decision, caller.Person, request.Reason, request.RowVersion),
            token => MayChangeAsync(caller, token), CancellationToken.None).ConfigureAwait(false);
        if (written.Outcome is IpRenewalWriteOutcome.Written or IpRenewalWriteOutcome.AlreadyWritten)
        {
            return (Results.Ok(new DecisionChanged(caller.RenewalId, request.Decision, written.Outcome == IpRenewalWriteOutcome.AlreadyWritten,
                DecisionFollowUpOf(wasAbandoned, request.Decision))), null);
        }

        return written.Code switch
        {
            IpRenewalDecisionRules.WriteNotHeldCode => (null, await NotThereAsync(caller.RenewalId, caller.Token, CancellationToken.None).ConfigureAwait(false)),
            IpRenewalDecisionRules.ChangedCode or IpRenewalDecisionRules.UnavailableCode => await LookAgainAsync(caller, request).ConfigureAwait(false),
            _ => (null, DecisionRefusalOf(written.Code)),
        };
    }

    /// <summary>What the row says after a write that met another version or was not answered: it holds this change, it was not changed, or somebody else changed it.
    /// A row that cannot be read or judged says none of these.</summary>
    private async Task<(IResult? Result, Refusal? Refusal)> LookAgainAsync(Caller caller, DecisionRequest request)
    {
        var look = await _decisions.LookAsync(caller.RenewalId, caller.RightId, CancellationToken.None).ConfigureAwait(false);
        if (look.Problem == IpRenewalDecisionRules.ChangedCode)
            return (null, PeriodChanged);
        if (look is not { Problem: null, Row: { } row })
            return (null, NotConfirmed);
        if (HoldsChange(row, caller, request) && await ChangeOfAsync(row, caller, request).ConfigureAwait(false) is { } made)
            return (Results.Ok(AsRecorded(made)), null);
        return (null, row.RowVersion == request.RowVersion ? DecisionNotChanged : PeriodChanged);
    }

    /// <summary>Whether the caller may change the decision now: Read and Write on the right, asked as the caller, and Write on the renewal. No answer is no.</summary>
    private async Task<bool> MayChangeAsync(Caller caller, CancellationToken ct)
    {
        const AccessRights needed = AccessRights.Read | AccessRights.Write;
        try
        {
            return await _callerAccess.GetCallerRightsForAuthorizationGateOrUnknownAsync(caller.Token, RightSet, caller.RightId, ct).ConfigureAwait(false) is { } held
                   && (held & needed) == needed && await RenewalRightsOf(caller.Person).MayWriteAsync(caller.RenewalId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogError("{Tag} access not checked | RenewalId: {RenewalId} | Code: {Code} | Exception: {ExceptionType}",
                Tag, caller.RenewalId, RightsNotAnsweredCode, ex.GetType().Name);
            return false;
        }
    }

    /// <summary>What no decision changes: a closed right, a design item's renewal, and one without a due date.</summary>
    private static Refusal? NotDecidable(IpRenewalLook look) =>
        RightClosed(look)
        ?? (look.Row!.DesignItemId is not null
            ? new(StatusCodes.Status409Conflict, IpErrorCodes.RenewalCloseDesignItem, $"The decision on the renewal of a design item is not changed here, {NotChanged}")
            : NoDueDate(look.Row));

    /// <summary>What the person is told for a code of W5 (<see cref="RefusalOf"/>), with the words of a decision where those of a close do not fit.</summary>
    /// <param name="ground">What the code was judged by; null when it is W5's own answer.</param>
    private static Refusal DecisionRefusalOf(string code, IpDecisionChangeGround? ground = null) => code switch
    {
        IpRenewalDecisionRules.ChangedCode => PeriodChanged,
        IpRenewalDecisionRules.LaterPeriodExistsCode => new(StatusCodes.Status409Conflict, IpErrorCodes.RenewalDecisionLaterPeriod,
            $"This right has a later renewal period, {NotChanged}"),
        // The period itself is open, so only the day for leaving Abandon is over.
        IpRenewalDecisionRules.DecisionClosedCode when ground is not null && ground.PeriodProblem != IpRenewalDecisionRules.DecisionClosedCode =>
            new(StatusCodes.Status409Conflict, IpErrorCodes.RenewalPeriodNotOpen,
                "The last day to pay this period has passed, so \"Do not pay\" can no longer be changed."),
        _ => RefusalOf(code),
    };

    /// <summary>What a change leaves to do in the Tasks.</summary>
    private static string? DecisionFollowUpOf(bool wasAbandoned, string decision) => (wasAbandoned, decision == IpRenewalDecisionKey.Abandon) switch
    {
        (true, false) => FollowUps.MissingTasksDailyCheck,
        (false, true) => FollowUps.OpenTasksStayOpen,
        _ => null,
    };

    /// <summary>The answer for a change that the row holds already, from its record.</summary>
    private static DecisionChanged AsRecorded(IpDecisionChangeFacts made) => new(made.RenewalId, made.ChangedDecision, AlreadyRecorded: true, DecisionFollowUpOf(
        made.PriorDecision == IpRenewalDecisionKey.Abandon || made.PriorOutcome == IpRenewalDecisionKey.OutcomeAbandoned, made.ChangedDecision));

    /// <summary>Whether the row holds the decision of <paramref name="request"/>, by this person and with this reason.</summary>
    private static bool HoldsChange(IpRenewalDecisionRow row, Caller caller, DecisionRequest request) =>
        IpRenewalDecisionKey.PriorText(row.Decision) == request.Decision && IpRenewalDecisionRules.ActorTextOf(row) == IpRenewalDecisionKey.ActorPerson
        && row.DecidedBy == caller.Person && IpRenewalDecisionRules.HoldsReason(row, request.Reason);

    /// <summary>
    /// The change this same person made of this very row with the same decision and the same reason, which the row holds now; null when there is none, as for a
    /// decision that a closed Task made. A record that cannot be checked is a fault.
    /// </summary>
    private async Task<IpDecisionChangeFacts?> ChangeOfAsync(IpRenewalDecisionRow row, Caller caller, DecisionRequest request)
    {
        var identities = _reinstatements.NewIdentities();
        var writer = await identities.OntologyWriterAsync(CancellationToken.None).ConfigureAwait(false)
                     ?? throw new InvalidOperationException("The record writer's identity is not known.");
        var answer = await _entities.RetrieveMultipleAsync(IpPeriodCloseRecords.QueryOf([caller.RightId], writer), CancellationToken.None).ConfigureAwait(false);
        if (answer is null or { MoreRecords: true })
            throw new InvalidOperationException("The Decision Records were not answered, or not all of them.");

        var reason = request.Reason is null ? null : IpPeriodCloseRecords.HashOf(request.Reason);
        foreach (var record in answer.Entities)
        {
            if (IpPeriodCloseRecords.StatedFactsOf(record) is not IpDecisionChangeFacts stated || stated.RenewalId != caller.RenewalId
                || stated.ChangedDecision != request.Decision || stated.ReasonHash != reason || !IpRenewalDecisionRules.IsOfThisRow(stated.RowCreatedOn, row)
                || !IpRenewalDecisionRules.HoldsRecord(row, stated, caller.Person))
            {
                continue;
            }

            switch (await IpPeriodCloseRecords.CheckAsync(record, caller.RightId, identities, CancellationToken.None).ConfigureAwait(false))
            {
                case IpPeriodRecordTrust.Trusted:
                    return stated;
                case IpPeriodRecordTrust.Unavailable:
                    throw new InvalidOperationException("The Decision Record cannot be checked now.");
            }
        }

        return null;
    }

    /// <summary><see cref="InstructionSaysDoNotRenew"/> when that is what the instruction says for the period and the caller may read every record that says it, with
    /// its instruction columns. Else null, also when that could not be asked; nothing is logged about it. Every question is asked each time, whatever the instruction
    /// is and whatever the other answers are, and only then is the instruction judged.</summary>
    private async Task<string?> InstructionNoticeAsync(Caller caller, IpRenewalLook look, CancellationToken ct)
    {
        try
        {
            var instruction = await _decisions.InstructionLookAsync(look, caller.RightId, ct).ConfigureAwait(false);

            // The caller's Read on the right itself is confirmed (CallerOfAsync).
            HashSet<(string Table, Guid Id)> readable = [(IpRenewalPeriodWriter.RightTable, caller.RightId)];
            foreach (var record in instruction.Above)
            {
                if (await IsYesAsync(async () => (await _callerAccess.GetPrincipalRightsAppOnlyOrUnknownAsync(
                        caller.Person, record.Table == IpRenewalPeriodWriter.RightTable ? RightSet : FamilySet, record.Id, ct).ConfigureAwait(false))
                        ?.HasFlag(AccessRights.Read) == true, ct).ConfigureAwait(false))
                {
                    readable.Add(record);
                }
            }

            HashSet<string> columns = [];
            foreach (var table in new[] { IpRenewalPeriodWriter.RightTable, IpFamilyInvariant.FamilyTable })
            {
                if (await IsYesAsync(() => IpRenewalReadRights.MayReadColumnsAsync(
                        _entities, caller.Person, table, IpRenewalDecisionWriter.InstructionColumns, ct), ct).ConfigureAwait(false))
                {
                    columns.Add(table);
                }
            }

            return instruction.DoNotRenewBy?.All(r => readable.Contains(r) && columns.Contains(r.Table)) == true ? InstructionSaysDoNotRenew : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return null;
        }
    }

    /// <summary>The answer of <paramref name="question"/>. No answer is no.</summary>
    private static async Task<bool> IsYesAsync(Func<Task<bool>> question, CancellationToken ct)
    {
        try
        {
            return await question().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return false;
        }
    }
}
