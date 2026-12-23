using Spaarke.Dataverse.Ip;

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

    /// <summary>The stored <c>sprk_periodnumber</c>: never evidence (a trusted row's period is the one its W3 id encodes).</summary>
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
/// <c>createdonbehalfby</c> empty) AND that sit at a W3 id of this right (and design item). A row a person created natively is ignored
/// entirely; users hold native Write on the table, so its stored values are not engine evidence. An unknown application identity
/// (<see cref="Guid.Empty"/>) trusts nothing.</para>
/// <para><b>At which period.</b> A row's period is the one its deterministic W3 id encodes (<see cref="IpRenewalRowId.RowIdOf"/>,
/// periods 1 to <see cref="IpRenewalRowId.MaxPeriod"/> recomputed), never its stored number, so a user's native edit of the number
/// never moves it. An application row at NO W3 id is ignored (uac-r2 063a AGREE, follow-up 1): its stored period would be the only evidence,
/// and that number is user-editable, as is <c>sprk_rightid</c> (a W3 row re-pointed from another right sits at no W3 id of this one).
/// Onboarding's import writer (task 070) must give its rows a discriminator users cannot edit (for example a deterministic import-id
/// namespace) before its rows count; until then they do not (#4395).</para>
/// <para><b>User-editable values that still feed the facts (accepted known limit, #4395).</b> On a trusted row: <c>sprk_rightid</c> (a
/// person re-pointing a W3 row away from its right drops it from that right's history; it is still found and restored at its id by W3),
/// <c>sprk_outcome</c>, <c>sprk_paidon</c> and <c>sprk_periodscovered</c> (a recorded row's span: no other evidence of a block payment
/// exists, so a native edit moves <c>lastRecordedPeriod</c> and <c>lastPaidPeriod</c>). The BFF's generic update refuses all four
/// (<c>IpRenewalRules</c>); native Write reaches them until #4395 closes them.</para>
/// </remarks>
internal static class IpRenewalHistory
{
    /// <summary>Whether the application created <paramref name="row"/>: created by <paramref name="me"/>, not on anyone's behalf.</summary>
    internal static bool CreatedByApplication(IIpRenewalHistoryRow row, Guid me) =>
        me != Guid.Empty && row.CreatedBy == me && row.CreatedOnBehalfBy is null;

    /// <summary>
    /// The rows of right <paramref name="rightId"/> (and <paramref name="designItemId"/>) that count, each at the period its W3 id encodes.
    /// Rows a person created, and application rows at no W3 id of this right (an import, or a W3 row re-pointed from another right), are
    /// left out.
    /// </summary>
    internal static IReadOnlyList<(int Period, T Row)> Trusted<T>(IEnumerable<T> rows, Guid rightId, Guid? designItemId, Guid me)
        where T : IIpRenewalHistoryRow
    {
        ArgumentNullException.ThrowIfNull(rows);
        var byId = IpRenewalPeriodRules.PeriodsById(rightId, designItemId);
        var trusted = new List<(int Period, T Row)>();
        foreach (var row in rows.Where(r => CreatedByApplication(r, me)))
        {
            // uac-r2 063a AGREE follow-up 1: only a W3 id is evidence. An application row at no W3 id (the import writer's, task 070, or a
            // W3 row re-pointed here from another right) is ignored until task 070 gives import rows a discriminator users cannot edit
            // (#4395); its stored period number is user-editable.
            if (byId.TryGetValue(row.Id, out var period))
                trusted.Add((period, row));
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
