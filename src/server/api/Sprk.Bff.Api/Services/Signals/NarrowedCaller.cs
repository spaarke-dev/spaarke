using System.Security.Claims;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Identity;

namespace Sprk.Bff.Api.Services.Signals;

/// <summary>
/// Whether the caller of one Decide-lane operation is <b>narrowed</b>: not a resolved internal systemuser (flagged external, unresolved,
/// or a lookup that failed). The one answer the worklist, the decision plan and the decision commit share (#4155, #4478).
/// </summary>
/// <remarks>
/// <para><b>Lazy, asked once.</b> Build one per operation. Nothing is looked up until <see cref="ExternalOrUnknown"/> or
/// <see cref="Narrowed"/> is first asked, and both share that one lookup. It is not kept beyond the operation: an internal answer is
/// read again by the next one (<see cref="ISystemUserIdentityResolver.IsExternalAsync"/>, "No per-request memo").</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> Existing: <see cref="SignalReadService.IsExternalOrUnknownCallerAsync"/>
/// is the rule, and the worklist read held the lazy pair and the failed-lookup rule privately. Extension: this is that pair, moved so the
/// plan and the commit use it; the rule stays where it is. Cost of doing nothing: each consumer states "a failed lookup is narrowed" and
/// "ask at most once" again, and the copies can disagree. Not a DI registration.</para>
/// </remarks>
internal sealed class NarrowedCaller
{
    /// <param name="user">The request's principal; null is unresolved.</param>
    /// <param name="logger">The operation's logger (a failed lookup is logged once, exception type only).</param>
    /// <param name="ct">The caller's cancellation, which both answers let through.</param>
    public NarrowedCaller(
        ICallerSystemUserResolver callerResolver, ISystemUserIdentityResolver systemUsers, ClaimsPrincipal? user, ILogger logger, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(callerResolver);
        ArgumentNullException.ThrowIfNull(systemUsers);
        ArgumentNullException.ThrowIfNull(logger);
        ExternalOrUnknown = new Lazy<Task<bool>>(
            () => SignalReadService.IsExternalOrUnknownCallerAsync(callerResolver, systemUsers, user, logger, ct));
        Narrowed = new Lazy<Task<bool>>(() => NarrowedAsync(ExternalOrUnknown, logger, ct));
    }

    /// <summary>External or unresolved. A lookup that fails THROWS, for a reader that must not go on without the answer.</summary>
    public Lazy<Task<bool>> ExternalOrUnknown { get; }

    /// <summary>The same answer with a failed lookup counted as narrowed (fail closed). Throws only for the caller's own cancellation.</summary>
    public Lazy<Task<bool>> Narrowed { get; }

    private static async Task<bool> NarrowedAsync(Lazy<Task<bool>> externalOrUnknown, ILogger logger, CancellationToken ct)
    {
        try
        {
            return await externalOrUnknown.Value.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(SuppressionEvents.WitnessReadFailed,
                "Signals: the caller's external flag could not be read ({ExceptionType}); the answer is narrowed as for an external caller (fail closed).",
                ex.GetType().Name);
            return true;
        }
    }
}
