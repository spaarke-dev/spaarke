namespace Sprk.Bff.Api.Services.Ip.Engine;

/// <summary>
/// Rules-engine task 405d: tells the rules engine that a routine stage change moved a right from Closed to an active stage, after the write. Called only by
/// <c>IpStageChange.ApplyAsync</c> (<c>IpCreatingActionWriterGuardTests</c>). It never throws and never changes the answer; it logs one line with ids and
/// codes. A signal the gateway did not take is an Error (<see cref="FailedCode"/>), because nothing repeats it. The answer
/// <see cref="IpRaiseOutcomeKind.NoEngine"/> is Information: no engine is configured, or it takes no reopen yet.
/// </summary>
/// <remarks><b>Component justification (CLAUDE.md section 11).</b> Existing: <see cref="IpReinstatementRaise"/> and <see cref="IpCreatingActionRaiser"/>.
/// Extension: the first names a Decision Record, which a routine reopen has none of; the second writes and raises the right's creating Action, which a
/// reopened right usually has already. Cost of doing nothing: the engine is not told that a closed right is active again.</remarks>
internal static class IpReopenRaise
{
    /// <summary>The code of a signal that was not taken; the reason's own code is logged beside it.</summary>
    internal const string FailedCode = "ip_reopen.raise_failed";

    internal const string NotWiredCode = "ip_engine.reopen_no_gateway";
    internal const string FaultCode = "ip_engine.reopen_fault";

    /// <summary>Hands the reopen of <paramref name="rightId"/>, conditional on <paramref name="movedFromVersion"/>, to the gateway, resolved inside the
    /// try.</summary>
    internal static async Task AfterReopenAsync(
        Func<IIpRulesEngineGateway?>? resolveGateway, Guid rightId, long movedFromVersion, Guid actingUserId, ILogger logger)
    {
        var taken = false;
        string code;
        try
        {
            if (resolveGateway?.Invoke() is { } gateway)
            {
                var outcome = await gateway.RaiseReopenedAsync(rightId, movedFromVersion, actingUserId, CancellationToken.None).ConfigureAwait(false);
                taken = outcome.Kind is IpRaiseOutcomeKind.Enqueued or IpRaiseOutcomeKind.AlreadyEnqueued or IpRaiseOutcomeKind.NoEngine;
                code = outcome.Code;
            }
            else
            {
                code = NotWiredCode;
            }
        }
        catch (Exception)
        {
            code = FaultCode;
        }

        if (taken)
        {
            logger.LogInformation("[IP-ENGINE] reopen | RightId: {RightId} | MovedFromVersion: {MovedFromVersion} | Code: {Code}",
                rightId, movedFromVersion, code);
        }
        else
        {
            logger.LogError("[IP-ENGINE] reopen not raised | RightId: {RightId} | MovedFromVersion: {MovedFromVersion} | Code: {Code} | Reason: {Reason}",
                rightId, movedFromVersion, FailedCode, code);
        }
    }
}
