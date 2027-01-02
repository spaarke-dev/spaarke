namespace Sprk.Bff.Api.Services.Ip.Renewals;

/// <summary>A renewal row as W5 would judge it now, for a route that has not written anything yet.</summary>
/// <param name="Row">The row; null with a <paramref name="Problem"/>.</param>
/// <param name="Period">Its period; 0 with a problem.</param>
/// <param name="RightClosed">Whether its right's lifecycle is Closed.</param>
/// <param name="Problem">Why the row takes nothing, as W5's own code; null when it can be judged further.</param>
internal sealed record IpRenewalLook(IpRenewalDecisionRow? Row, int Period, bool RightClosed, string? Problem);

/// <summary>What the stored renewal instruction says for a period, for a route that tells a person.</summary>
/// <param name="Above">The parent and the family that the right names, in this order, whatever the instruction is.</param>
/// <param name="DoNotRenewBy">The records that "do not renew" comes from: the right, and each record above it that is read for that. Null when that is not what the
/// instruction says, or when a record it rests on was not found.</param>
internal sealed record IpInstructionLook(IReadOnlyList<(string Table, Guid Id)> Above, IReadOnlyList<(string Table, Guid Id)>? DoNotRenewBy);

/// <summary>What a change of the decision on a period is judged by besides the chosen decision: the right's statements, its reinstatement and its later periods,
/// read at one moment. THE one judgement under the lease and of a preview.</summary>
/// <param name="Problem">Why no decision can be judged, as W5's own code: the period is stated as closed by mistake, or something could not be read or used.
/// </param>
/// <param name="NowUtc">W5's clock.</param>
internal sealed record IpDecisionChangeGround(IpRenewalDecisionRow Row, string? Problem, int? SkippedThroughPeriod, bool HasLaterPeriod, DateTime NowUtc)
{
    /// <summary>Why no decision at all can be made now; null when that depends on the decision.</summary>
    internal string? PeriodProblem => Problem ?? IpRenewalDecisionRules.ChangeProblemOfThePeriod(Row, SkippedThroughPeriod, HasLaterPeriod);

    /// <summary>Why W5 would not store <paramref name="decision"/>; null when it would.</summary>
    internal string? ProblemOf(string decision, string? reason) =>
        Problem ?? (VerdictOf(decision, Guid.Empty, reason) is { Kind: IpRenewalDecisionVerdictKind.Refuse } refused ? refused.Code : null);

    /// <summary>The verdict, when there is no <see cref="Problem"/>. Its decided-on is the record's to replace.</summary>
    internal IpRenewalDecisionVerdict VerdictOf(string decision, Guid by, string? reason) => IpRenewalDecisionRules.DecideChange(
        Row, decision, by, IpRenewalDecisionKey.NextDecidedOn(NowUtc, Row.DecidedOn), reason, NowUtc, SkippedThroughPeriod, HasLaterPeriod);
}

/// <summary>
/// What W5 would say about a row, asked before a Decision Record is written for it: the same reads and the same rules, without the lease and without a write.
/// It is a preview. W5 judges everything again under the lease, and that judgement decides.
/// </summary>
/// <remarks><b>Component justification (CLAUDE.md section 11).</b> Existing: the judgement under the lease. Extension: this uses its parts; the judgement
/// itself needs a Decision Record that exists. Cost of doing nothing: a route that closes a period by hand writes a record for each request that W5 refuses, or
/// has a second copy of W5's rules.</remarks>
internal sealed partial class IpRenewalDecisionWriter
{
    /// <summary>The row at <paramref name="renewalId"/> of right <paramref name="rightId"/>, with <see cref="PersonCloseRowColumns"/>. A fault propagates.
    /// Read as the application: the caller has decided who may ask.</summary>
    internal async Task<IpRenewalLook> LookAsync(Guid renewalId, Guid rightId, CancellationToken ct)
    {
        var me = await _entities.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        var read = await JudgedRowAsync(renewalId, rightId, me, PersonCloseRowColumns, ct).ConfigureAwait(false);
        return new IpRenewalLook(read.Row, read.Period, read.Right?.Closed == true, read.Problem);
    }

    /// <summary>Why W5 would not close the period of <paramref name="look"/> for a person; null when it would. A fault propagates.</summary>
    internal async Task<string?> PersonCloseProblemAsync(IpRenewalLook look, Guid rightId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(look);
        if (look is not { Problem: null, Row: { } row })
            return look.Problem ?? IpRenewalDecisionRules.NotFoundCode;
        if (look.RightClosed)
            return IpRenewalDecisionRules.NotFoundCode;
        var reinstatement = await ReinstatementAsync(rightId, ct).ConfigureAwait(false);
        return reinstatement switch
        {
            IpLastingReinstatement.Unavailable => IpRenewalPeriodRules.ReinstatementUnavailableCode,
            IpLastingReinstatement.NotTrusted => IpRenewalPeriodRules.ReinstatementNotTrustedCode,
            _ when !IpRenewalDecisionRules.TakesPersonClose(row, reinstatement.SkippedThroughPeriod) => IpRenewalDecisionRules.DecisionClosedCode,
            _ => IpRenewalDecisionRules.DatesFit(row) ? null : IpRenewalDecisionRules.DatesDoNotFitCode,
        };
    }

    /// <summary>What a change of the decision on the period of <paramref name="look"/>, which has no problem, would be judged by now. A fault propagates, but for
    /// the statements (<see cref="IpRenewalDecisionRules.StatementsUnreadableCode"/>).</summary>
    internal async Task<IpDecisionChangeGround> DecisionChangeGroundAsync(IpRenewalLook look, Guid rightId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(look);
        if (look is not { Problem: null, Row: { } row })
            throw new ArgumentException("The row takes no judgement.", nameof(look));
        var me = await _entities.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        return await ChangeGroundOfRowAsync(row, look.Period, rightId, me, ct).ConfigureAwait(false);
    }

    private async Task<IpDecisionChangeGround> ChangeGroundOfRowAsync(IpRenewalDecisionRow row, int period, Guid rightId, Guid me, CancellationToken ct)
    {
        IpDecisionChangeGround No(string problem) => new(row, problem, null, false, default);

        IpMistakeStatements statements;
        try
        {
            statements = await _mistakes.ReadAsync([rightId], ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogError("[IP-RENEWAL-DECISION] statements not read | RightId: {RightId} | RenewalId: {RenewalId} | Exception: {ExceptionType}",
                rightId, row.Id, ex.GetType().Name);
            return No(IpRenewalDecisionRules.StatementsUnreadableCode);
        }

        if (IpRenewalDecisionRules.IsStatedAsMistake(statements, row, rightId, period))
            return No(IpRenewalDecisionRules.MistakeStatedCode);

        var reinstatement = await ReinstatementAsync(rightId, ct).ConfigureAwait(false);
        if (reinstatement is IpLastingReinstatement.NotTrusted)
            return No(IpRenewalPeriodRules.ReinstatementNotTrustedCode);
        var (problem, skippedThrough) = await LaterPeriodProblemAsync(row, period, rightId, me, reinstatement, ct).ConfigureAwait(false);
        var later = problem == IpRenewalDecisionRules.LaterPeriodExistsCode;
        return problem is not null && !later ? No(problem) : new(row, null, skippedThrough, later, _time.GetUtcNow().UtcDateTime);
    }

    /// <summary>
    /// The instruction for the period of <paramref name="look"/>. The caller asks whether the person may read every record <see cref="IpInstructionLook.Above"/> the
    /// right before it uses what the instruction says. A fault propagates.
    /// </summary>
    internal async Task<IpInstructionLook> InstructionLookAsync(IpRenewalLook look, Guid rightId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(look);
        var facts = await StandingFactsAsync(rightId, ct).ConfigureAwait(false);
        List<(string Table, Guid Id)> above = [];
        if (facts.ParentId is { } parent)
            above.Add((IpRenewalPeriodWriter.RightTable, parent));
        if (facts.FamilyId is { } family)
            above.Add((IpFamilyInvariant.FamilyTable, family));
        return new IpInstructionLook(above, DoNotRenewBy(facts, look, rightId));
    }

    private static List<(string Table, Guid Id)>? DoNotRenewBy(IpRenewalStandingFacts facts, IpRenewalLook look, Guid rightId)
    {
        var derived = IpRenewalDecisionRules.StandingDecisionOf(facts, look.Period, look.Row?.DueDate);
        if (derived is not { Decision: IpRenewalDecisionKey.DoNotRenew, LevelUnread: false })
            return null;

        List<(string Table, Guid Id)> records = [(IpRenewalPeriodWriter.RightTable, rightId)];
        if (derived.Source == IpFactCodes.InstructionSourceRight)
            return records;
        if (facts.ParentId is { } parent)
            records.Add((IpRenewalPeriodWriter.RightTable, parent));
        if (derived.Source == IpFactCodes.InstructionSourceParent)
            return records;
        if (facts.FamilyId is not { } family)
            return null;
        records.Add((IpFamilyInvariant.FamilyTable, family));
        return records;
    }

    /// <summary>Why the period of <paramref name="look"/> could not become Abandoned (<see cref="LaterPeriodProblemAsync"/>); null when it could. A fault
    /// propagates.</summary>
    internal async Task<string?> AbandonProblemAsync(IpRenewalLook look, Guid rightId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(look);
        if (look is not { Problem: null, Row: { } row })
            return look.Problem ?? IpRenewalDecisionRules.NotFoundCode;
        var me = await _entities.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        return (await LaterPeriodProblemAsync(row, look.Period, rightId, me, ct).ConfigureAwait(false)).Problem;
    }
}
