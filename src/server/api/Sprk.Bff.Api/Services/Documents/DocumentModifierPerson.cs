using System.Security.Claims;
using Sprk.Bff.Api.Services.Ai.Context;

namespace Sprk.Bff.Api.Services.Documents;

/// <summary>
/// The person behind a document change a SIGNED-IN caller makes — the <c>systemuserid</c> the BFF stamps in
/// <c>sprk_modifiedbyperson</c> (<see cref="Spaarke.Dataverse.DocumentModifierPersonColumn"/>; GitHub #3677).
/// </summary>
/// <remarks>
/// <para><b>One resolution, no new service.</b> The caller resolves through the existing <see cref="ICallerSystemUserResolver"/>
/// (the cached oid to systemuser cross-reference every route already uses, disabled users excluded) — the same oid the creates
/// resolve for <c>sprk_createdbyperson</c> through <c>RecordRequester.OfCaller</c>, without the owner decision a create needs and an
/// update does not. This static only maps that answer to a <see cref="Guid"/>.</para>
/// <para><b>Fails to nobody.</b> A caller that does not resolve (no oid, a workforce-home token, no active systemuser) or a lookup
/// that faults (or times out inside the lookup) answers <c>null</c>, and the writer records nobody: never the application user, and never
/// a refused or failed change (the person is informational, so a hiccup in finding them must not undo the edit). Only the
/// caller's own cancellation propagates.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> (1) Existing: <see cref="ICallerSystemUserResolver"/>; the creates' person
/// comes out of <c>IRecordOwnershipResolver.ResolveOwnerAsync</c>, which also decides an owner team (a rule an update must not
/// run). (2) Extension: the resolver answers a string-typed union; three callers would each repeat the parse and the fault
/// handling, so this is the one place. (3) Cost of doing nothing: three divergent copies of "who made this change".</para>
/// </remarks>
public static class DocumentModifierPerson
{
    /// <summary>
    /// The caller's <c>systemuserid</c>, or <c>null</c> when the caller does not resolve to a person (or the lookup faulted).
    /// A <c>null</c> <paramref name="resolver"/> (a host that does not register one; the routes take it as an optional service so
    /// they always map) also answers <c>null</c>: the change records nobody.
    /// </summary>
    public static async Task<Guid?> ResolveAsync(
        ICallerSystemUserResolver? resolver, ClaimsPrincipal? caller, ILogger logger, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(logger);
        if (resolver is null)
        {
            logger.LogDebug("No caller resolver is registered; the document change records no modifier person.");
            return null;
        }

        try
        {
            var resolution = await resolver.ResolveAsync(caller, ct).ConfigureAwait(false);
            if (resolution.IsResolved
                && Guid.TryParse(resolution.SystemUserId, out var systemUserId)
                && systemUserId != Guid.Empty)
            {
                return systemUserId;
            }

            logger.LogInformation(
                "The caller does not resolve to a Dataverse systemuser ({Reason}); the document change records no modifier person.",
                resolution.UnresolvedReason ?? "unknown");
            return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // A cancellation the CALLER did not ask for (an inner lookup timeout) is a failed lookup like any other: the change is
            // still made and records nobody. Only the caller's own cancellation propagates.
            logger.LogWarning(ex, "The caller's systemuser could not be read; the document change records no modifier person.");
            return null;
        }
    }
}
