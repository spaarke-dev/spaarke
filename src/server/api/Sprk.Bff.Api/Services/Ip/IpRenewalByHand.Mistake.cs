using System.Globalization;
using System.Text.Json;
using Sprk.Bff.Api.Services.Ip.Engine;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Signals;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>
/// spaarke-ip-module-r1, close a renewal period by hand (slice S6): a person states that a period was closed by mistake, records its true outcome, and sees both
/// before that. An IP administrator records the true outcome when the statement's own record cannot be trusted.
/// </summary>
/// <remarks>
/// <para><b>The statement</b> writes one Decision Record and no row: until its true outcome is recorded, the period counts as not settled
/// (<see cref="IpClosedByMistakeReader"/>). Its record's id is computed from the row, so a row has one statement for each time it was closed by hand.</para>
/// <para><b>The true outcome</b> writes a Decision Record, then the row through W5, then raises. It needs a trusted statement in force.</para>
/// <para><b>When the statement is not trusted</b> the ordinary route takes no answer. The administrator's way takes one, by an entry of its own in W5, and uses
/// nothing that the damaged record says: its id must be the one computed from the row. That record stays as it is. Known limit: when the row already holds the
/// true outcome and that outcome's own record cannot be trusted either, neither way takes an answer, and an administrator is told so in a text of their own.</para>
/// </remarks>
internal sealed partial class IpRenewalByHand
{
    /// <summary>A statement in force about the period.</summary>
    /// <param name="Trusted">False: an administrator has to look at it, and records the true outcome.</param>
    internal sealed record StatedMistake(Guid StatementId, DateTime? StatedOn, bool Trusted);

    /// <summary>One true outcome, and why it cannot be recorded now; <paramref name="Refusal"/> null: it can.</summary>
    internal sealed record CorrectionOption(string Outcome, PreviewRefusal? Refusal);

    /// <summary>What the form shows about a period that may have been closed by mistake.</summary>
    /// <param name="StatementRefusal">Why a mistake cannot be stated now; null: it can.</param>
    internal sealed record MistakePreview(
        int Period, string? DueDate, string? LastPayableDate, string Outcome, string? PaidOn, string RowVersion, StatedMistake? Stated, PreviewRefusal? StatementRefusal,
        IReadOnlyList<CorrectionOption> Answers);

    /// <summary>The mistake is stated.</summary>
    /// <param name="FollowUp">One of <see cref="FollowUps"/>, or null.</param>
    internal sealed record MistakeStated(Guid RenewalId, Guid StatementId, bool AlreadyRecorded, string? FollowUp)
    {
        /// <summary>As <see cref="PeriodClosed.FollowsWithDailyCheck"/>.</summary>
        public bool FollowsWithDailyCheck => FollowUp is not null;
    }

    /// <summary>The true outcome is recorded.</summary>
    /// <param name="FollowUp">One of <see cref="FollowUps"/>, or null.</param>
    internal sealed record TrueOutcomeRecorded(Guid RenewalId, string Outcome, bool AlreadyRecorded, string? FollowUp)
    {
        /// <summary>As <see cref="PeriodClosed.FollowsWithDailyCheck"/>.</summary>
        public bool FollowsWithDailyCheck => FollowUp is not null;
    }

    private sealed record StatementRequest(string Reason, string RowVersion);

    private sealed record TrueOutcomeRequest(Guid StatementId, string Outcome, DateOnly? PaidOn, string? Reference, string Reason, string RowVersion);

    /// <summary>The earliest date a person can give for a payment. An earlier one is a slip of the keys.</summary>
    internal static readonly DateOnly EarliestPaidOn = new(1900, 1, 1);

    private static Refusal CorrectionInvalid(string problem) => new(StatusCodes.Status400BadRequest, IpErrorCodes.RenewalCorrectionInvalid, problem);

    private static (StatementRequest? Request, Refusal? Refusal) ParseStatement(JsonElement body)
    {
        var (values, problem) = PropertiesOf(body, ["reason", "rowVersion"]);
        if (values is null)
            return (null, CorrectionInvalid(problem!));
        if (RowVersionOf(values["rowVersion"]) is not { } version)
            return (null, CorrectionInvalid("'rowVersion' must be the version that was shown."));
        return ReasonOf(values["reason"]) is { } reason ? (new StatementRequest(reason, version), null) : (null, ReasonRequired);
    }

    private static (TrueOutcomeRequest? Request, Refusal? Refusal) ParseTrueOutcome(JsonElement body, DateTimeOffset now)
    {
        (TrueOutcomeRequest?, Refusal?) No(string problem) => (null, CorrectionInvalid(problem));

        var (values, problem) = PropertiesOf(body, ["statementId", "outcome", "reason", "rowVersion"], ["paidOn", "reference"]);
        if (values is null)
            return No(problem!);
        if (!Guid.TryParseExact(TextOf(values["statementId"]), "D", out var statement) || statement == Guid.Empty)
            return No("'statementId' must be the id of the statement that was shown.");
        if (TextOf(values["outcome"]) is not { } outcome || !IpRenewalDecisionKey.TrueOutcomes.Contains(outcome, StringComparer.Ordinal))
            return No("'outcome' must be PAID, PAID_OTHER_CHANNEL, NOT_PAYABLE or ABANDONED.");
        if (RowVersionOf(values["rowVersion"]) is not { } version)
            return No("'rowVersion' must be the version that was shown.");

        DateOnly? paidOn = null;
        string? reference = null;
        if (outcome == IpRenewalDecisionKey.OutcomePaid)
        {
            if (!values.TryGetValue("paidOn", out var paid)
                || !DateOnly.TryParseExact(TextOf(paid), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var on))
            {
                return No("'paidOn' must be the date the fee was paid, as yyyy-MM-dd.");
            }

            if (on < EarliestPaidOn)
                return No($"The date the fee was paid must be {Text(EarliestPaidOn)} or later.");
            if (on > IpOfficeLocalDate.LatestToday(now))
                return No("The date the fee was paid cannot be in the future.");
            if (!values.TryGetValue("reference", out var named)
                || TextOf(named)?.Trim() is not { Length: > 0 and <= IpPeriodCloseRecords.ReferenceMaxLength } text)
            {
                return No($"'reference' must be the reference of the payment, 1 to {IpPeriodCloseRecords.ReferenceMaxLength} characters.");
            }

            (paidOn, reference) = (on, text);
        }
        else if (values.ContainsKey("paidOn") || values.ContainsKey("reference"))
        {
            return No("'paidOn' and 'reference' stand only with the outcome PAID.");
        }

        return ReasonOf(values["reason"]) is { } reason
            ? (new TrueOutcomeRequest(statement, outcome, paidOn, reference, reason, version), null)
            : (null, ReasonRequired);
    }

    // =====================================================================================
    // What the form shows
    // =====================================================================================

    /// <summary>What the form shows about period <paramref name="renewalId"/>: how it is closed, a mistake that is stated, and what can be recorded now. It opens with
    /// Read on the renewal rows, as the statement does; without Write on this row no true outcome can be recorded, and each says so. Writes nothing.</summary>
    internal Task<IResult> PreviewMistakeAsync(Guid renewalId, string? callerToken, string traceId, CancellationToken ct) => AnswerAsync(renewalId, traceId, async () =>
    {
        var (caller, notHeld) = await CallerOfAsync(renewalId, callerToken, writes: false, ct).ConfigureAwait(false);
        if (caller is null)
            return (null, notHeld);
        if (!await _availability.IsAvailableAsync(IpRenewalCloseRoute.TrueOutcome, null, ct).ConfigureAwait(false))
            return (null, NotAvailable());
        if (await RenewalsRefusalAsync(caller, changesRow: false, ct).ConfigureAwait(false) is { } notReadable)
            return (null, notReadable);

        var look = await _decisions.LookAsync(renewalId, caller.RightId, ct).ConfigureAwait(false);
        if (look is not { Problem: null, Row: { RowVersion: { } version } row })
            return (null, RefusalOf(look.Problem ?? string.Empty));
        if (await StatementsAsync(caller, ct).ConfigureAwait(false) is not { } statements)
            return (null, MistakeUnreadable);

        var expected = ExpectedStatementOf(caller, look)?.RecordId;
        var stated = statements.InForce.FirstOrDefault(s => s.StatementId == expected) ?? statements.InForce.FirstOrDefault(s => s.RenewalId == renewalId);
        var mayRecord = await RenewalRightsOf(caller.Person).MayWriteAsync(renewalId, ct).ConfigureAwait(false);
        var answers = new List<CorrectionOption>();
        foreach (var outcome in IpRenewalDecisionKey.TrueOutcomes)
            answers.Add(new CorrectionOption(outcome, ShownOf(await WhyNotNowAsync(outcome).ConfigureAwait(false))));

        return (Results.Ok(new MistakePreview(
            look.Period, Text(row.DueDate), Text(row.GraceEnd ?? row.DueDate), IpRenewalDecisionKey.OutcomeText(row.Outcome), Text(row.PaidOn), version,
            stated is null ? null : new StatedMistake(stated.StatementId, stated.StatedOn, stated.Trusted),
            ShownOf(await WhyNotStatedNowAsync().ConfigureAwait(false)), answers)), null);

        async Task<Refusal?> WhyNotStatedNowAsync() =>
            !await _availability.IsAvailableAsync(IpRenewalCloseRoute.StateMistake, null, ct).ConfigureAwait(false) ? NotAvailable()
            : NoDueDate(row) ?? (expected is null ? MistakeNotApplicable : stated is not null ? AlreadyStated : RightClosed(look));

        async Task<Refusal?> WhyNotNowAsync(string outcome)
        {
            if (!await _availability.IsAvailableAsync(IpRenewalCloseRoute.TrueOutcome, outcome, ct).ConfigureAwait(false))
                return NotAvailable();
            if (!mayRecord)
                return MayNotRecord;
            if (stated is null)
                return MistakeNotStated;
            return NoDueDate(row) ?? (stated.Trusted ? null : MistakeNotTrusted) ?? RightClosed(look) ?? await AbandonProblemAsync(outcome, look, caller, ct).ConfigureAwait(false);
        }
    }, ct);

    private static PreviewRefusal? ShownOf(Refusal? refusal) => refusal is null ? null : new PreviewRefusal(refusal.Code, refusal.Detail);

    // =====================================================================================
    // The statement
    // =====================================================================================

    /// <summary>
    /// States that period <paramref name="renewalId"/> was closed by mistake. A statement that is there already is checked before anything is answered about it:
    /// one that cannot be trusted is never a success. One that was written a moment ago and does not read back as trusted is not confirmed; the same request
    /// again then finds it, and hears what is wrong with it.
    /// </summary>
    internal Task<IResult> StateMistakeAsync(Guid renewalId, JsonElement body, string? callerToken, string traceId, CancellationToken ct) => AnswerAsync(renewalId, traceId, async () =>
    {
        var (request, invalid) = ParseStatement(body);
        if (request is null)
            return (null, invalid);
        var (caller, notHeld) = await CallerOfAsync(renewalId, callerToken, writes: true, ct).ConfigureAwait(false);
        if (caller is null)
            return (null, notHeld);
        if (!await _availability.IsAvailableAsync(IpRenewalCloseRoute.StateMistake, null, ct).ConfigureAwait(false))
            return (null, NotAvailable());
        if (await RenewalsRefusalAsync(caller, changesRow: false, ct).ConfigureAwait(false) is { } notReadable)
            return (null, notReadable);

        var look = await _decisions.LookAsync(renewalId, caller.RightId, ct).ConfigureAwait(false);
        if (look is not { Problem: null, Row: { CreatedOn: not null } row })
            return (null, RefusalOf(look.Problem ?? string.Empty));
        if (NoDueDate(row) is { } noDueDate)
            return (null, noDueDate);
        if (ExpectedStatementOf(caller, look) is not { } facts)
            return (null, MistakeNotApplicable);

        var stored = await TrustOfAsync(facts.RecordId, caller, ct).ConfigureAwait(false);
        if (stored is not null and not IpPeriodRecordTrust.Trusted)
            return (null, NotUsable(stored));
        if (stored is null && (RightClosed(look) ?? (request.RowVersion != row.RowVersion ? Changed : null)) is { } refusal)
            return (null, refusal);

        return await FromTheWriteOnAsync(renewalId, async () =>
        {
            DecisionRecordWriteResult written;
            try
            {
                // It decides as well whether a statement that is there is this request's: the same person and the same reason.
                written = await _records.WriteIpPeriodCorrectionAsync(
                    IpPeriodCorrection.Mistake(facts, caller.Person, request.Reason), _reinstatements.NewIdentities(), CancellationToken.None).ConfigureAwait(false);
            }
            catch (DecisionRecordRefusedException refused) when (refused.IsOtherContent)
            {
                return (null, AlreadyStated);
            }

            if (await TrustOfAsync(facts.RecordId, caller, CancellationToken.None).ConfigureAwait(false) is not IpPeriodRecordTrust.Trusted and var kept)
                return (null, kept is IpPeriodRecordTrust.NotTrusted ? NotConfirmed : NotUsable(kept));

            var raised = await IpPeriodCloseRaise.AfterStatementAsync(
                () => _gateway, facts, row.DueDate!.Value, row.GraceEnd ?? row.DueDate.Value, _time.GetUtcNow(), caller.Person, _logger).ConfigureAwait(false);
            return (Results.Ok(new MistakeStated(renewalId, facts.RecordId, written.AlreadyRecorded, FollowUpOf(raised))), null);
        }).ConfigureAwait(false);
    }, ct);

    /// <summary>The statement that would be about the row as it is: null unless a person can have closed it with that outcome.</summary>
    private static IpMistakeStatementFacts? ExpectedStatementOf(Caller caller, IpRenewalLook look) =>
        look.Row is { CreatedOn: { } createdOn } row && IsClosedByHand(row)
            ? new IpMistakeStatementFacts(
                caller.RenewalId, caller.RightId, row.DesignItemId, look.Period, IpRenewalDecisionKey.ToStoredSecond(createdOn),
                IpRenewalDecisionKey.OutcomeText(row.Outcome), row.DecidedOn)
            : null;

    /// <summary>What the trust check says of the Decision Record at <paramref name="recordId"/>; null when there is none. A fault propagates.</summary>
    private async Task<IpPeriodRecordTrust?> TrustOfAsync(Guid recordId, Caller caller, CancellationToken ct)
    {
        var record = await RecordAtAsync(recordId, ct).ConfigureAwait(false);
        return record is null ? null : await IpPeriodCloseRecords.CheckAsync(record, caller.RightId, _reinstatements.NewIdentities(), ct).ConfigureAwait(false);
    }

    private async Task<Microsoft.Xrm.Sdk.Entity?> RecordAtAsync(Guid recordId, CancellationToken ct) =>
        (await _entities.RetrieveMultipleAsync(IpPeriodCloseRecords.QueryOfRecord(recordId), ct).ConfigureAwait(false)
         ?? throw new InvalidOperationException("The Decision Record was not answered.")).Entities.FirstOrDefault();

    // =====================================================================================
    // The true outcome
    // =====================================================================================

    /// <summary>Records the true outcome of period <paramref name="renewalId"/>, which a trusted statement in force says was closed by mistake.</summary>
    internal Task<IResult> RecordTrueOutcomeAsync(Guid renewalId, JsonElement body, string? callerToken, string traceId, CancellationToken ct) =>
        AnswerAsync(renewalId, traceId, async () =>
        {
            var (request, invalid) = ParseTrueOutcome(body, _time.GetUtcNow());
            if (request is null)
                return (null, invalid);
            var (caller, notHeld) = await CallerOfAsync(renewalId, callerToken, writes: true, ct).ConfigureAwait(false);
            return caller is null ? (null, notHeld) : await TrueOutcomeAsync(caller, request, ofUntrusted: false, ct).ConfigureAwait(false);
        }, ct);

    /// <summary>
    /// The same for a statement whose record cannot be trusted, for an IP administrator only: the route's group checks that role, as the caller. The caller's
    /// Read and Write on the right are checked here as on every route.
    /// </summary>
    internal Task<IResult> RecordTrueOutcomeOfUntrustedStatementAsync(Guid renewalId, JsonElement body, string? callerToken, string traceId, CancellationToken ct) =>
        AnswerAsync(renewalId, traceId, async () =>
        {
            var (request, invalid) = ParseTrueOutcome(body, _time.GetUtcNow());
            if (request is null)
                return (null, invalid);
            var (caller, notHeld) = await CallerOfAsync(renewalId, callerToken, writes: true, ct).ConfigureAwait(false);
            return caller is null ? (null, notHeld) : await TrueOutcomeAsync(caller, request, ofUntrusted: true, ct).ConfigureAwait(false);
        }, ct);

    /// <summary>What both ways share once the caller's access is confirmed: the availability, the row, the statement, the record, W5 and the raise.</summary>
    private async Task<(IResult? Result, Refusal? Refusal)> TrueOutcomeAsync(Caller caller, TrueOutcomeRequest request, bool ofUntrusted, CancellationToken ct)
    {
        if (!await _availability.IsAvailableAsync(IpRenewalCloseRoute.TrueOutcome, request.Outcome, ct).ConfigureAwait(false))
            return (null, NotAvailable());
        if (await RenewalsRefusalAsync(caller, changesRow: true, ct).ConfigureAwait(false) is { } notReadable)
            return (null, notReadable);

        var look = await _decisions.LookAsync(caller.RenewalId, caller.RightId, ct).ConfigureAwait(false);
        if (look is not { Problem: null, Row: { CreatedOn: not null } row })
            return (null, RefusalOf(look.Problem ?? string.Empty));
        if (NoDueDate(row) is { } noDueDate)
            return (null, noDueDate);
        if (await StatementsAsync(caller, ct).ConfigureAwait(false) is not { } statements)
            return (null, MistakeUnreadable);
        if (statements.OfEarlierRows.Contains(request.StatementId))
            return (null, StatementOfEarlierRow);
        if (statements.Clashes.Any(c => c.StatementId == request.StatementId))
            return (null, RefusalOf(IpRenewalDecisionRules.StatementAnswersDifferCode));

        var facts = new IpTrueOutcomeFacts(
            caller.RenewalId, caller.RightId, row.DesignItemId, look.Period, request.StatementId, request.Outcome, request.PaidOn,
            request.Reference is { } reference ? IpPeriodCloseRecords.HashOf(reference) : null, caller.Person, IpPeriodCloseRecords.HashOf(request.Reason));
        if (statements.InForce.FirstOrDefault(s => s.StatementId == request.StatementId) is not { } stated)
            return await SettledAsync(caller, request, facts, look, statements, ofUntrusted, ct).ConfigureAwait(false);

        // One way for each kind of statement: each rule refuses the other's.
        if (ofUntrusted)
        {
            if (IpRenewalDecisionRules.UntrustedStatementProblem(statements, facts = facts with { StatementNotTrustedCode = stated.NotTrustedCode }, row, look.Period) is { } damaged)
                return (null, RefusalOf(damaged, facts));
        }
        else if (IpRenewalDecisionRules.StatementProblem(statements, request.StatementId, row) is { } problem)
        {
            return (null, RefusalOf(problem));
        }

        if ((RightClosed(look) ?? (request.RowVersion != row.RowVersion ? Changed : null)
             ?? await AbandonProblemAsync(request.Outcome, look, caller, ct).ConfigureAwait(false)) is { } refusal)
        {
            return (null, refusal);
        }

        return await FromTheWriteOnAsync(caller.RenewalId, async () =>
        {
            await _records.WriteIpPeriodCorrectionAsync(
                IpPeriodCorrection.TrueOutcome(facts, row.DecidedOn, request.Reason, request.Reference), _reinstatements.NewIdentities(), CancellationToken.None)
                .ConfigureAwait(false);
            return await TrueOutcomeRecordedAsync(caller, request, facts, look, repeat: false).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    /// <summary>W5 writes the row with the outcome that <paramref name="facts"/> record, or says that it already holds it; then the raise. An
    /// outcome that was there already is raised again only when it is certain that nobody stated the period as closed by mistake once more since.</summary>
    private async Task<(IResult? Result, Refusal? Refusal)> TrueOutcomeRecordedAsync(
        Caller caller, TrueOutcomeRequest request, IpTrueOutcomeFacts facts, IpRenewalLook look, bool repeat)
    {
        Task<bool> MayWrite(CancellationToken token) => RenewalRightsOf(caller.Person).MayWriteAsync(facts.RenewalId, token);
        var written = facts.StatementNotTrustedCode is null
            ? await _decisions.RecordCorrectedOutcomeAsync(
                IpRenewalDecisionInput.ForCorrection(facts.RenewalId, facts.TrueOutcome, facts.StatementId, facts.RecordId, request.Reason, request.RowVersion),
                MayWrite, CancellationToken.None).ConfigureAwait(false)
            : await _decisions.RecordOutcomeOfUntrustedStatementAsync(
                IpRenewalDecisionInput.ForUntrustedStatement(facts.RenewalId, facts.TrueOutcome, facts.StatementId, facts.RecordId, request.Reason, request.RowVersion),
                MayWrite, CancellationToken.None).ConfigureAwait(false);
        if (written.Outcome is not (IpRenewalWriteOutcome.Written or IpRenewalWriteOutcome.AlreadyWritten))
        {
            return (null, repeat && SaysNothingOfARepeat(written.Code) ? NotConfirmed
                : await AfterARefusalAsync(written.Code, facts, look.Row!, caller).ConfigureAwait(false));
        }

        var alreadyRecorded = repeat || written.Outcome == IpRenewalWriteOutcome.AlreadyWritten;
        (IResult?, Refusal?) Recorded(string? followUp) => (Results.Ok(new TrueOutcomeRecorded(facts.RenewalId, facts.TrueOutcome, alreadyRecorded, followUp)), null);
        if (alreadyRecorded)
        {
            // Only the record says when the outcome was written, and the id of a statement about it is computed from that. A repeat comes with the record's facts;
            // else the same request wrote the row while this one was on its way, and the record is read here.
            var recorded = repeat ? facts
                : (await TrustOfAsync(facts.RecordId, caller, CancellationToken.None).ConfigureAwait(false) as IpPeriodRecordTrust.Trusted)?.Facts as IpTrueOutcomeFacts;
            if (recorded is null)
                return Recorded(FollowUps.NotConfirmed);
            if (await RaisesAgainAsync(caller, facts.RecordId, StatementAfter(recorded, look.Row!)).ConfigureAwait(false) is { Raises: false } not)
                return Recorded(not.FollowUp);
        }

        var due = look.Row!.DueDate!.Value;
        var raised = await IpPeriodCloseRaise.AfterTrueOutcomeAsync(
            () => _gateway, facts, due, look.Row.GraceEnd ?? due, _time.GetUtcNow(), _logger).ConfigureAwait(false);
        return Recorded(FollowUpOf(raised));
    }

    /// <summary>The id of a statement about <paramref name="row"/> as <paramref name="recorded"/> wrote it; null for an outcome that no person closes by hand.</summary>
    private static Guid? StatementAfter(IpTrueOutcomeFacts recorded, IpRenewalDecisionRow row) =>
        IpRenewalDecisionKey.PersonCloseOutcomes.Contains(recorded.TrueOutcome)
            ? new IpMistakeStatementFacts(
                recorded.RenewalId, recorded.RightId, recorded.DesignItemId, recorded.PeriodNumber, IpRenewalDecisionKey.ToStoredSecond(row.CreatedOn!.Value),
                recorded.TrueOutcome, recorded.DecidedOnToWrite).RecordId
            : null;

    /// <summary>
    /// The statement is not in force. This same request may have settled it: then nothing is recorded, and the engine is told again. Else the person hears that
    /// it is settled, with the date of a payment and nothing of its reference or of whose answer it was, or that there is no such statement about this period.
    /// </summary>
    private async Task<(IResult? Result, Refusal? Refusal)> SettledAsync(
        Caller caller, TrueOutcomeRequest request, IpTrueOutcomeFacts facts, IpRenewalLook look, IpMistakeStatements statements, bool ofUntrusted, CancellationToken ct)
    {
        // The administrator's record names why the statement was not trusted, which cannot be asked of a settled one: each reason has a record id of its own.
        var own = ofUntrusted ? IpPeriodCloseRecords.NotTrustedCodes.Select(code => facts with { StatementNotTrustedCode = code }) : [facts];
        foreach (var candidate in own)
        {
            switch (await TrustOfAsync(candidate.RecordId, caller, ct).ConfigureAwait(false))
            {
                case IpPeriodRecordTrust.Trusted { Facts: IpTrueOutcomeFacts recorded } when IpRenewalDecisionRules.HoldsRecord(look.Row!, recorded, caller.Person):
                    return await FromTheWriteOnAsync(caller.RenewalId, () => TrueOutcomeRecordedAsync(caller, request, recorded, look, repeat: true)).ConfigureAwait(false);
                case IpPeriodRecordTrust.Unavailable:
                    return (null, MistakeUnreadable);
            }
        }

        // Settled with a true outcome that counts, whatever the statement's own record says: the reader finds it by that true outcome too.
        if (statements.Settled.Concat(statements.SettledNotTrusted)
            .Any(s => s.StatementId == request.StatementId && s.RenewalId == caller.RenewalId && s.SettledOn is not null))
        {
            return (null, OutcomeRecorded(look.Row!));
        }

        var statement = await RecordAtAsync(request.StatementId, ct).ConfigureAwait(false);
        var settled = statement is not null && IpPeriodCloseRecords.KindOf(statement) == IpPeriodRecordKind.Mistake
                      && statement.GetAttributeValue<Microsoft.Xrm.Sdk.EntityReference>(IpReinstatementRecord.RightColumn)?.Id == caller.RightId
                      && (IpPeriodCloseRecords.StatedFactsOf(statement)?.RenewalId ?? caller.RenewalId) == caller.RenewalId;
        return (null, settled ? OutcomeRecorded(look.Row!) : MistakeNotStated);
    }

    /// <summary>
    /// The person's answer after W5 refused a true outcome whose record exists. The statements are read again, so it says whether the period still counts as not
    /// settled; when that cannot be told, nothing is said of it.
    /// </summary>
    private async Task<Refusal> AfterARefusalAsync(string code, IpTrueOutcomeFacts facts, IpRenewalDecisionRow before, Caller caller)
    {
        var refusal = code == IpRenewalDecisionRules.RecordOfEarlierRowCode ? StatementOfEarlierRow : RefusalOf(code, facts);
        if (code is IpRenewalDecisionRules.UnavailableCode or IpRenewalDecisionRules.WriteNotHeldCode)
            return refusal;
        try
        {
            var statements = await StatementsAsync(caller, CancellationToken.None).ConfigureAwait(false);
            if (statements?.InForce.Any(s => s.StatementId == facts.StatementId) == true)
                return refusal with { Detail = $"{refusal.Detail} The mistake is still stated, so the period counts as not settled." };
            if (statements is not null && code is IpRenewalDecisionRules.ChangedCode or IpRenewalDecisionRules.StatementNotInForceCode
                && await _decisions.LookAsync(caller.RenewalId, caller.RightId, CancellationToken.None).ConfigureAwait(false) is { Problem: null, Row: { } now }
                && now.DecidedOn != before.DecidedOn)
            {
                return OutcomeRecorded(now);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning("{Tag} not read again after a refusal | RenewalId: {RenewalId} | Exception: {ExceptionType}", Tag, caller.RenewalId, ex.GetType().Name);
        }

        return refusal;
    }

    /// <summary>The right's statements; null when they cannot be read, which the reader has logged.</summary>
    private async Task<IpMistakeStatements?> StatementsAsync(Caller caller, CancellationToken ct)
    {
        try
        {
            return await _mistakes.ReadAsync([caller.RightId], ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogError("{Tag} statements not read | RenewalId: {RenewalId} | Exception: {ExceptionType}", Tag, caller.RenewalId, ex.GetType().Name);
            return null;
        }
    }

    /// <summary>Why the period cannot become Abandoned, for that outcome: there is a later period, or the renewals cannot be judged.</summary>
    private async Task<Refusal?> AbandonProblemAsync(string outcome, IpRenewalLook look, Caller caller, CancellationToken ct) =>
        outcome == IpRenewalDecisionKey.OutcomeAbandoned && await _decisions.AbandonProblemAsync(look, caller.RightId, ct).ConfigureAwait(false) is { } problem
            ? RefusalOf(problem)
            : null;

    private static Refusal? RightClosed(IpRenewalLook look) => look.RightClosed ? RefusalOf(IpRenewalDecisionRules.NotFoundCode) : null;

    // =====================================================================================
    // The texts
    // =====================================================================================

    private static Refusal NotUsable(IpPeriodRecordTrust? trust) => trust is IpPeriodRecordTrust.NotTrusted ? MistakeNotTrusted : MistakeUnreadable;

    /// <summary>Of a true outcome in the preview: the code is the one that recording it answers.</summary>
    private static Refusal MayNotRecord { get; } = new(StatusCodes.Status404NotFound, IpErrorCodes.RecordNotFound,
        "You may not record the true outcome of this period. Ask an administrator.");

    private static Refusal MistakeNotTrusted { get; } = new(StatusCodes.Status500InternalServerError, IpErrorCodes.RenewalMistakeNotTrusted,
        "The Decision Record of this mistake cannot be used, so the period was not changed and counts as not settled. Ask an IP administrator to look at it.");

    /// <summary>To an administrator, whose way it is that takes an answer to a statement that is not trusted: this one cannot be matched to the row.</summary>
    private static Refusal MistakeNotTrustedByAdministrator { get; } = MistakeNotTrusted with
    {
        Detail = "The Decision Record of this mistake cannot be used, and it does not fit the period as it is now, so the period was not changed and counts as not "
                 + "settled. The true outcome cannot be recorded here. Contact support: the Decision Records of this period have to be checked.",
    };

    /// <summary><see cref="RefusalOf(string)"/> for a true outcome, whose facts say whether it was sent the administrator's way.</summary>
    private static Refusal RefusalOf(string code, IpTrueOutcomeFacts facts) =>
        code == IpRenewalDecisionRules.StatementNotTrustedCode && facts.StatementNotTrustedCode is not null ? MistakeNotTrustedByAdministrator : RefusalOf(code);

    private static Refusal MistakeUnreadable { get; } = new(StatusCodes.Status503ServiceUnavailable, IpErrorCodes.RenewalMistakeUnreadable,
        "Whether this period is stated as closed by mistake could not be read. Send the same request again in a few minutes: it is never recorded twice.");

    private static Refusal MistakeNotApplicable { get; } = new(StatusCodes.Status409Conflict, IpErrorCodes.RenewalMistakeNotApplicable,
        $"Only a period closed as paid by another channel or as not payable can be stated as closed by mistake, {NotChanged}");

    private static Refusal AlreadyStated { get; } = new(StatusCodes.Status409Conflict, IpErrorCodes.RenewalMistakeAlreadyStated,
        $"The result of this period is already stated as wrong, {NotChanged} Record its true outcome.");

    private static Refusal MistakeNotStated { get; } = new(StatusCodes.Status409Conflict, IpErrorCodes.RenewalMistakeNotStated,
        $"This period is not stated as closed by mistake, {NotChanged} State the mistake first.");

    private static Refusal StatementTrusted { get; } = new(StatusCodes.Status409Conflict, IpErrorCodes.RenewalMistakeTrusted,
        $"The Decision Record of this mistake is in order, {NotChanged} Record the true outcome in the ordinary way.");

    private static Refusal StatementOfEarlierRow { get; } = new(StatusCodes.Status409Conflict, IpRenewalDecisionRules.RecordOfEarlierRowCode,
        $"This renewal was deleted and created again after the mistake was stated, {NotChanged} Reload it.");

    private static Refusal OutcomeRecorded(IpRenewalDecisionRow row) => new(StatusCodes.Status409Conflict, IpErrorCodes.RenewalTrueOutcomeRecorded,
        row.Outcome == IpFactCodes.OutcomePaid && row.PaidOn is { } on
            ? $"The true outcome of this period is already recorded: paid on {Text(on)}. The period was not changed."
            : $"The true outcome of this period is already recorded, {NotChanged} Reload it to see it.");
}
