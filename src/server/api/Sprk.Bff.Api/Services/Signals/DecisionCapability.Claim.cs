using Microsoft.AspNetCore.Http;

namespace Sprk.Bff.Api.Services.Signals;

/// <summary>spaarke-intake-pipeline-r1 task 025: the generic claim of a Decide-lane Work Item (see <see cref="IDecisionCapability.ClaimAsync"/>).</summary>
public sealed partial class DecisionCapability
{
    /// <summary>
    /// The order is uac-r2's pin 1: the Signal as the caller (SignalCoreRecordAccess), then the handler, whose own record check (the core
    /// record as the caller) runs before anything that could answer differently (membership, contact, the kill switch, the state). Every
    /// failed record check, a Signal outside the Decide lane and a core table with no handler are the same uniform 404.
    /// </summary>
    public async Task<SignalClaimResult> ClaimAsync(HttpContext? http, Guid signalId, CancellationToken ct)
    {
        if (http is null || !HasSignedInCaller(http.User))
        {
            return SignalClaimResult.UserContextRequired(signalId);
        }

        // uac-r2 F4 (2026-11-30): readability only. The Do-lane "mine" rule is not asked here: it could answer 503 or 403 for a
        // readable Do-lane Signal before the record checks, and the claim route answers every non-Decide lane with the uniform 404
        // below anyway (no handler). The only Unavailable left is a fault reading a no-core Do-lane Signal's subject, which can never
        // be claimed, so it is the same 404 (uac-r2 pins P3/P4: nothing but the uniform 404 before both record checks pass).
        var decision = await _signalAccess.AuthorizeAsync(signalId, ct, enforceDoLaneMine: false);
        if (decision.Outcome != SignalAccessOutcome.Allowed)
        {
            return SignalClaimResult.NotAllowed(
                signalId, decision.Outcome == SignalAccessOutcome.Unavailable ? SignalAccessOutcome.NotFound : decision.Outcome);
        }

        // The core record is the Signal's own link, as the access check read it as the caller; the client names only the Signal.
        if (WorkItemClaims.HandlerFor(_claimHandlers, decision.Lane, decision.CoreTable) is not { } handler
            || decision.CoreId is not { } coreId
            || coreId == Guid.Empty)
        {
            return SignalClaimResult.NotAllowed(signalId, SignalAccessOutcome.NotFound);
        }

        return SignalClaimResult.Handled(signalId, await handler.ClaimAsync(http, coreId, ct));
    }
}
