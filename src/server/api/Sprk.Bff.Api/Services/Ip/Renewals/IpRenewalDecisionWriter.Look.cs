namespace Sprk.Bff.Api.Services.Ip.Renewals;

/// <summary>A renewal row as W5 would judge it now, for a route that has not written anything yet.</summary>
/// <param name="Row">The row; null with a <paramref name="Problem"/>.</param>
/// <param name="Period">Its period; 0 with a problem.</param>
/// <param name="RightClosed">Whether its right's lifecycle is Closed.</param>
/// <param name="Problem">Why the row takes nothing, as W5's own code; null when it can be judged further.</param>
internal sealed record IpRenewalLook(IpRenewalDecisionRow? Row, int Period, bool RightClosed, string? Problem);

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
            _ => IpRenewalDecisionRules.TakesPersonClose(row, reinstatement.SkippedThroughPeriod) ? null : IpRenewalDecisionRules.DecisionClosedCode,
        };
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
