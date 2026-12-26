namespace Sprk.Bff.Api.Services.Ip.Engine;

/// <summary>
/// spaarke-ip-module-r1 task 064 slice R1a: tells the rules engine that a right was reinstated, after the transaction committed. Called only by
/// <c>IpStageChange.ReinstateAsync</c>, for the first request and for a repeat of it on a right that is not Closed again (<c>IpCreatingActionWriterGuardTests</c>). It never throws and
/// never changes the answer; it logs one line with ids and a code.
/// </summary>
/// <remarks><b>Component justification (CLAUDE.md section 11).</b> Existing: <see cref="IpCreatingActionRaiser"/>. Extension: it writes and raises a
/// right's creating Action; a reinstatement's own record is what the engine reads, and there is no Action to write. Cost of doing nothing: the engine
/// is never told that renewals start again.</remarks>
internal static class IpReinstatementRaise
{
    internal const string NotWiredCode = "ip_engine.reinstatement_no_gateway";
    internal const string FaultCode = "ip_engine.reinstatement_fault";

    /// <summary>Hands the reinstatement's Decision Record <paramref name="recordId"/> to the gateway, resolved inside the try.</summary>
    internal static async Task AfterReinstatementAsync(
        Func<IIpRulesEngineGateway?>? resolveGateway, Guid recordId, Guid rightId, Guid actingUserId, ILogger logger)
    {
        string code;
        try
        {
            code = resolveGateway?.Invoke() is { } gateway
                ? (await gateway.RaiseReinstatementAsync(recordId, rightId, actingUserId, CancellationToken.None).ConfigureAwait(false)).Code
                : NotWiredCode;
        }
        catch (Exception)
        {
            code = FaultCode;
        }

        if (code is NotWiredCode or FaultCode)
            logger.LogWarning("[IP-ENGINE] reinstatement not raised | RightId: {RightId} | RecordId: {RecordId} | Code: {Code}", rightId, recordId, code);
        else
            logger.LogInformation("[IP-ENGINE] reinstatement | RightId: {RightId} | RecordId: {RecordId} | Code: {Code}", rightId, recordId, code);
    }
}
