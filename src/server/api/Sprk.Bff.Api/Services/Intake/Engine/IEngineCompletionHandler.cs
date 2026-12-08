using Sprk.Bff.Api.Services.Jobs;

namespace Sprk.Bff.Api.Services.Intake.Engine;

/// <summary>
/// Handles the engine completions of the operations it claims (specialist-legal-agents-contracts-r2 task 014; ADR-004 A2, ADR-052).
/// <see cref="IntakeEngineCompletionProcessor"/> reads <c>intake-engine-completions</c>, parses the envelope and hands each completion to the
/// ONE handler that claims its operation: intake's <see cref="IntakeEngineCompletionJobHandler"/> claims <c>segment</c> and <c>redline</c>;
/// the contract agents' handler claims <see cref="ContractEngineOperations"/>.
/// </summary>
/// <remarks>
/// <para><b>Fail closed.</b> The operation in a completion is UNTRUSTED input (the engine container parses untrusted documents). A handler
/// must confirm the run id is a run of its own kind and that the dispatch key matches what it recorded before it changes anything; a
/// completion for another kind of run changes nothing.</para>
/// <para>Handlers read only the envelope fields (operation, run id, dispatch attempt, outcome and check outcome, through
/// <see cref="IntakeEngineCompletion"/>); the output prefix is derived from the run id (<see cref="IntakeEngineDispatchId.OutPrefix"/>), never read
/// from a message.</para>
/// <para>Registered scoped as its own concrete type, with its claims (<see cref="EngineCompletionClaim"/>, one singleton per operation, added
/// by <see cref="EngineCompletionClaims.ClaimEngineCompletions{THandler}"/> beside the handler's own registration). The processor builds its
/// operation → handler-type map ONCE at startup from the claims alone, without constructing a handler (<see cref="EngineCompletionRouting"/>),
/// and per message resolves only the handler type that claims the operation: a fault in one handler's construction cannot touch another's.</para>
/// </remarks>
public interface IEngineCompletionHandler
{
    /// <summary>
    /// Handles one completion of a claimed operation. <paramref name="job"/> is the Job Contract it arrived in (its id, correlation id and
    /// attempt; the payload is already parsed into <paramref name="completion"/>). Returns the outcome the processor settles the message by.
    /// </summary>
    Task<JobOutcome> HandleAsync(JobContract job, IntakeEngineCompletion completion, CancellationToken ct);
}

/// <summary>
/// One operation claimed by one handler type: a static descriptor, registered as a singleton beside the handler's own registration. Nothing
/// is constructed to read it.
/// </summary>
/// <param name="Operation">The operation (one of <see cref="EngineOperations.IsKnown"/>).</param>
/// <param name="HandlerType">The <see cref="IEngineCompletionHandler"/> type registered in DI that handles it.</param>
public sealed record EngineCompletionClaim(string Operation, Type HandlerType);

/// <summary>Registration of <see cref="EngineCompletionClaim"/> descriptors.</summary>
public static class EngineCompletionClaims
{
    /// <summary>
    /// Claims <paramref name="operations"/> for <typeparamref name="THandler"/>. Only the claims are added: the handler is registered
    /// (scoped, as its concrete type) by the caller.
    /// </summary>
    internal static IServiceCollection ClaimEngineCompletions<THandler>(this IServiceCollection services, params string[] operations)
        where THandler : class, IEngineCompletionHandler
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(operations);
        foreach (var operation in operations)
        {
            services.AddSingleton(new EngineCompletionClaim(operation, typeof(THandler)));
        }

        return services;
    }
}

/// <summary>The operation → handler-type map of <see cref="IntakeEngineCompletionProcessor"/>, and the closed reason of a completion no handler claims.</summary>
public static class EngineCompletionRouting
{
    /// <summary>The dead-letter reason of a completion whose operation is in the union but has no registered handler: never retried.</summary>
    public const string NoHandlerReason = "engine.no_handler";

    /// <summary>The (closed) dead-letter description that goes with <see cref="NoHandlerReason"/>.</summary>
    public const string NoHandlerDescription = "No handler is registered for this engine operation";

    /// <summary>
    /// Builds the map from the registered claims, constructing nothing. Throws <see cref="InvalidOperationException"/> when an operation
    /// is claimed twice, a claim is outside the union (<see cref="EngineOperations.IsKnown"/>) or names a type that is not an
    /// <see cref="IEngineCompletionHandler"/>, or when <c>segment</c> or <c>redline</c> is not claimed by anyone: a misconfigured host
    /// must not start (there is no fallback registration).
    /// </summary>
    public static IReadOnlyDictionary<string, Type> BuildMap(IEnumerable<EngineCompletionClaim> claims)
    {
        ArgumentNullException.ThrowIfNull(claims);
        var map = new Dictionary<string, Type>(StringComparer.Ordinal);
        foreach (var claim in claims)
        {
            if (!EngineOperations.IsKnown(claim.Operation))
            {
                throw new InvalidOperationException(
                    $"{claim.HandlerType.Name} claims an operation that is not one of the engine job's operations: '{claim.Operation}'.");
            }

            if (!typeof(IEngineCompletionHandler).IsAssignableFrom(claim.HandlerType))
            {
                throw new InvalidOperationException(
                    $"{claim.HandlerType.Name} claims the engine operation '{claim.Operation}' but is not an {nameof(IEngineCompletionHandler)}.");
            }

            if (!map.TryAdd(claim.Operation, claim.HandlerType))
            {
                throw new InvalidOperationException(
                    $"The engine operation '{claim.Operation}' is claimed by both {map[claim.Operation].Name} and {claim.HandlerType.Name}.");
            }
        }

        foreach (var required in new[] { IntakeEngineOperations.Segment, IntakeEngineOperations.Redline })
        {
            if (!map.ContainsKey(required))
            {
                throw new InvalidOperationException(
                    $"The engine operation '{required}' is not claimed by any handler: intake's completion handler must be registered with its claim.");
            }
        }

        return map;
    }
}
