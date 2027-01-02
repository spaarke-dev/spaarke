namespace Sprk.Bff.Api.Services.Ip.Renewals;

/// <summary>What a right's renewal history says about the lapse a reinstatement reverses.</summary>
/// <param name="Period">The lapsed period; null when none is found.</param>
/// <param name="DueDate">The due date of that period's row.</param>
/// <param name="StillOpen">Whether that row is still open (no outcome, or on hold); null when no period is found.</param>
/// <param name="HasDesignItemRows">Whether the right has renewal rows for design items. They are never searched for the lapsed period, so a person
/// is told to look at them.</param>
internal sealed record IpLapsedPeriod(int? Period, DateOnly? DueDate, bool? StillOpen, bool HasDesignItemRows);

/// <summary>
/// spaarke-ip-module-r1 task 064 slice R1a: the two questions a reinstatement and the stage route ask of a right's renewal history
/// (<see cref="IpRenewalHistory"/>, already judged). Pure.
/// </summary>
/// <remarks><b>Component justification (CLAUDE.md section 11).</b> Existing: <see cref="IpRenewalHistory"/> (last recorded, last paid, open period) and
/// <see cref="IpRenewalDecisionRules"/> (one row's decision). Extension: neither says which period lapsed; their tests of a row are used here. Cost of
/// doing nothing: the person, the Decision Record and the rules engine would each work out the lapsed period for themselves.</remarks>
internal static class IpReinstatementRules
{
    /// <summary>
    /// THE lapsed period, from the rows without a design item: the highest of (a) a row whose pipeline is Lapsed and (b) an abandoned or a not paid row, each only
    /// when neither its period nor a later one is paid, and (c) an open row whose due date is before <paramref name="reinstatedOn"/>. A row that covers
    /// several periods counts through its last one, for the period and for what is paid. The due date and <see cref="IpLapsedPeriod.StillOpen"/> are
    /// those of the row chosen.
    /// </summary>
    /// <param name="history">The right's history, its rows read with their <c>createdon</c>.</param>
    /// <param name="reinstatedOn">The day of the office's decision.</param>
    /// <param name="inForce">The right's statements "closed by mistake" that are in force. A row with one counts as not settled: its payment is none, and it
    /// counts through (c) as an open row does. <see cref="IpLapsedPeriod.StillOpen"/> stays what the row holds: closed.</param>
    /// <remarks>
    /// <para>A row whose pipeline is Lapsed counts through (a) only, also when it has no outcome: (c) would let it count although its period or a later one is paid.
    /// An open row with any other pipeline counts through (c), whatever is paid later.</para>
    /// <para><see cref="ShowsALapse"/> differs from this on purpose; see its remarks.</para>
    /// </remarks>
    internal static IpLapsedPeriod LapsedPeriod(
        IpRenewalJudgedHistory<IpRenewalDecisionRow>.Readable history, DateOnly reinstatedOn, IReadOnlyList<IpClosedByMistake> inForce)
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(inForce);
        var rows = history.Series(null)
            .Select(r => (Last: IpFactCodes.LastPeriodCovered(r.Period, r.Row.PeriodsCovered), r.Period, r.Row, Answer: IpClosedByMistakeRules.LapseAnswer(r.Row, inForce)))
            .ToList();
        var lastPaid = rows.Where(r => r.Answer != IpLapseAnswer.NotKnownYet && IpFactCodes.IsPaidOutcome(r.Row.Outcome)).Select(r => r.Last).DefaultIfEmpty(0).Max();

        var lapsed = rows
            .Where(r => ((r.Row.Pipeline == IpRenewalDecisionRules.PipelineLapsed || r.Answer == IpLapseAnswer.Lapse) && lastPaid < r.Last)
                        || (r.Row.Pipeline != IpRenewalDecisionRules.PipelineLapsed
                            && (r.Answer == IpLapseAnswer.NotKnownYet || IpFactCodes.IsOpenOutcome(r.Row.Outcome)) && r.Row.DueDate is { } due && due < reinstatedOn))
            .OrderByDescending(r => r.Last).ThenByDescending(r => r.Period)
            .Select(r => r.Row)
            .FirstOrDefault();

        var designItems = history.DesignItemIds.Count > 0;
        return lapsed is null
            ? new IpLapsedPeriod(null, null, null, designItems)
            : new IpLapsedPeriod(IpFactCodes.LastPeriodCovered(lapsed.PeriodNumber!.Value, lapsed.PeriodsCovered), lapsed.DueDate,
                IpFactCodes.IsOpenOutcome(lapsed.Outcome), designItems);
    }

    /// <summary>
    /// Whether any row, with or without a design item, shows that the right lapsed: its pipeline is Lapsed, its outcome is Not paid, or it is abandoned and its last payable
    /// date (the grace end, else the due date) has passed at <paramref name="nowUtc"/>. No usable zone, or no date, counts as passed: the stage
    /// route then asks for a reinstatement.
    /// </summary>
    /// <remarks>This differs from <see cref="LapsedPeriod"/> on purpose, and the two must not be aligned: a row whose pipeline is Lapsed always asks for a
    /// reinstatement here, also when a later period is paid, because the right did lapse; there, such a row is not the period to reinstate. A statement that a
    /// period was closed by mistake is no lapse by itself, so it is not asked here: the row's own abandonment or lapse is.</remarks>
    internal static bool ShowsALapse(IpRenewalJudgedHistory<IpRenewalDecisionRow>.Readable history, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(history);
        return history.DesignItemIds.Select(id => (Guid?)id).Prepend(null).SelectMany(history.Series).Any(r =>
            r.Row.Pipeline == IpRenewalDecisionRules.PipelineLapsed
            || r.Row.Outcome == IpFactCodes.OutcomeNotPaid
            || (IsAbandoned(r.Row) && (!IpOfficeLocalDate.HasZone(r.Row.OfficeZoneId) || IpRenewalDecisionRules.LapseDatePassed(r.Row, nowUtc))));
    }

    /// <summary>Whether the row stands as abandoned: its outcome, or an Abandon decision on a row that is still open. A decision left on a row that was
    /// then paid, cancelled or found not payable does not count.</summary>
    internal static bool IsAbandoned(IpRenewalDecisionRow row) =>
        IpRenewalDecisionRules.IsAbandoned(row) && (row.Outcome == IpFactCodes.OutcomeAbandoned || IpFactCodes.IsOpenOutcome(row.Outcome));
}
