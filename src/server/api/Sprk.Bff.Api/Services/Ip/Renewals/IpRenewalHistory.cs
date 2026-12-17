namespace Sprk.Bff.Api.Services.Ip.Renewals;

/// <summary>The stored values of a <c>sprk_iprenewal</c> row that decide whether, at which period and how far, it counts as renewal history.</summary>
internal interface IIpRenewalHistoryRow
{
    /// <summary>The row id (<c>sprk_iprenewalid</c>).</summary>
    Guid Id { get; }

    /// <summary><c>createdby</c>.</summary>
    Guid? CreatedBy { get; }

    /// <summary><c>createdonbehalfby</c>.</summary>
    Guid? CreatedOnBehalfBy { get; }

    /// <summary>The stored <c>sprk_periodnumber</c>: evidence only for an application row at no W3 id.</summary>
    int? PeriodNumber { get; }

    /// <summary>The stored <c>sprk_periodscovered</c> (null reads as 1).</summary>
    int? PeriodsCovered { get; }

    /// <summary>The stored <c>sprk_outcome</c> option value.</summary>
    long? Outcome { get; }
}

/// <summary>
/// spaarke-ip-module-r1 task 063 (uac-r2 pass 1 F2, ruling 2b): THE one judgement of a right's renewal history, shared by W3's invariant
/// (<see cref="IpRenewalPeriodRules.Decide"/>) and the fact read model's <c>renewal</c> and <c>parent.lastPaidPeriod</c>
/// (<see cref="IpFactReadModel"/>), so the engine plans from exactly the history W3 enforces.
/// </summary>
/// <remarks>
/// <para><b>Which rows count.</b> Only rows the application created with no on-behalf-of (<c>createdby</c> = the BFF identity,
/// <c>createdonbehalfby</c> empty): W3's own rows and onboarding's import writer's (task 070). A row a person created natively is ignored
/// entirely; users hold native Write on the table, so its stored values are not engine evidence. An unknown application identity
/// (<see cref="Guid.Empty"/>) trusts nothing.</para>
/// <para><b>At which period.</b> A W3 row's period is the one its deterministic id encodes (<see cref="IpRenewalPeriodRules.RowIdOf"/>,
/// periods 1 to <see cref="IpRenewalPeriodRules.MaxPeriod"/> recomputed), never its stored number, so a user's native edit of the number
/// never moves it. An application row at no W3 id (an import) has only its stored period as evidence, and that is used.</para>
/// <para><b>How far (accepted known limit, #4395).</b> A recorded row's span is its stored <c>sprk_periodscovered</c>: no other evidence of a
/// block payment exists, so a native user edit of that column on a recorded row moves <c>lastRecordedPeriod</c> and <c>lastPaidPeriod</c>.</para>
/// </remarks>
internal static class IpRenewalHistory
{
    /// <summary>Whether the application created <paramref name="row"/>: created by <paramref name="me"/>, not on anyone's behalf.</summary>
    internal static bool CreatedByApplication(IIpRenewalHistoryRow row, Guid me) =>
        me != Guid.Empty && row.CreatedBy == me && row.CreatedOnBehalfBy is null;

    /// <summary>
    /// The rows of right <paramref name="rightId"/> (and <paramref name="designItemId"/>) that count, each at its trusted period: the period
    /// its W3 id encodes, else (an application row at no W3 id) its stored period. Rows a person created, and application rows with no period
    /// at all, are left out.
    /// </summary>
    internal static IReadOnlyList<(int Period, T Row)> Trusted<T>(IEnumerable<T> rows, Guid rightId, Guid? designItemId, Guid me)
        where T : IIpRenewalHistoryRow
    {
        ArgumentNullException.ThrowIfNull(rows);
        var byId = IpRenewalPeriodRules.PeriodsById(rightId, designItemId);
        var trusted = new List<(int Period, T Row)>();
        foreach (var row in rows.Where(r => CreatedByApplication(r, me)))
        {
            if (byId.TryGetValue(row.Id, out var period))
                trusted.Add((period, row));
            else if (row.PeriodNumber is { } stored)
                trusted.Add((stored, row));
        }

        return trusted;
    }

    /// <summary>The last recorded period: the highest last period a recorded row covers (period + covered − 1), or null.</summary>
    internal static int? LastRecordedPeriod<T>(IEnumerable<(int Period, T Row)> trusted)
        where T : IIpRenewalHistoryRow =>
        trusted.Where(t => IpFactCodes.IsRecordedOutcome(t.Row.Outcome))
            .Select(t => (int?)IpFactCodes.LastPeriodCovered(t.Period, t.Row.PeriodsCovered))
            .Max();

    /// <summary>
    /// The paid row that pays furthest, and the last period it covers (uac-r2 pass 1 F1: a paid block is paid through its last period, the
    /// same count as <see cref="LastRecordedPeriod{T}"/>); ties go to the later paid date (<paramref name="paidOn"/>). Null when nothing is paid.
    /// </summary>
    internal static (int Period, T Row)? LastPaid<T>(IEnumerable<(int Period, T Row)> trusted, Func<T, DateOnly?> paidOn)
        where T : IIpRenewalHistoryRow
    {
        ArgumentNullException.ThrowIfNull(paidOn);
        return trusted.Where(t => IpFactCodes.IsPaidOutcome(t.Row.Outcome))
            .Select(t => (Period: IpFactCodes.LastPeriodCovered(t.Period, t.Row.PeriodsCovered), t.Row))
            .OrderByDescending(t => t.Period).ThenByDescending(t => paidOn(t.Row) ?? DateOnly.MinValue)
            .Select(t => ((int Period, T Row)?)t)
            .FirstOrDefault();
    }

    /// <summary>The lowest open period (no outcome, or on hold), or null.</summary>
    internal static int? OpenPeriod<T>(IEnumerable<(int Period, T Row)> trusted)
        where T : IIpRenewalHistoryRow =>
        trusted.Where(t => IpFactCodes.IsOpenOutcome(t.Row.Outcome)).Select(t => (int?)t.Period).Min();
}
