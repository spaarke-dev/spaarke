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
/// <para>Registered scoped. The processor builds its operation → handler map from every registration (<see cref="EngineCompletionRouting"/>)
/// and fails at startup on a duplicate claim or a claim outside the operation union (<see cref="EngineOperations.IsKnown"/>).</para>
/// </remarks>
public interface IEngineCompletionHandler
{
    /// <summary>The operations this handler owns. Startup fails when an operation is claimed twice or is not in the union.</summary>
    IReadOnlyCollection<string> Operations { get; }

    /// <summary>
    /// Handles one completion of a claimed operation. <paramref name="job"/> is the Job Contract it arrived in (its id, correlation id and
    /// attempt; the payload is already parsed into <paramref name="completion"/>). Returns the outcome the processor settles the message by.
    /// </summary>
    Task<JobOutcome> HandleAsync(JobContract job, IntakeEngineCompletion completion, CancellationToken ct);
}

/// <summary>The operation → handler map of <see cref="IntakeEngineCompletionProcessor"/>, and the closed reason of a completion no handler claims.</summary>
public static class EngineCompletionRouting
{
    /// <summary>The dead-letter reason of a completion whose operation is in the union but has no registered handler: never retried.</summary>
    public const string NoHandlerReason = "engine.no_handler";

    /// <summary>The (closed) dead-letter description that goes with <see cref="NoHandlerReason"/>.</summary>
    public const string NoHandlerDescription = "No handler is registered for this engine operation";

    /// <summary>
    /// Builds the map. Throws <see cref="InvalidOperationException"/> when an operation is claimed by two handlers or is not in the union
    /// (<see cref="EngineOperations.IsKnown"/>): a misconfigured host must not start.
    /// </summary>
    public static IReadOnlyDictionary<string, IEngineCompletionHandler> BuildMap(IEnumerable<IEngineCompletionHandler> handlers)
    {
        ArgumentNullException.ThrowIfNull(handlers);
        var map = new Dictionary<string, IEngineCompletionHandler>(StringComparer.Ordinal);
        foreach (var handler in handlers)
        {
            foreach (var operation in handler.Operations)
            {
                if (!EngineOperations.IsKnown(operation))
                {
                    throw new InvalidOperationException(
                        $"{handler.GetType().Name} claims an operation that is not one of the engine job's operations: '{operation}'.");
                }

                if (!map.TryAdd(operation, handler))
                {
                    throw new InvalidOperationException(
                        $"The engine operation '{operation}' is claimed by both {map[operation].GetType().Name} and {handler.GetType().Name}.");
                }
            }
        }

        return map;
    }

    /// <summary>
    /// Every handler registered as an <see cref="IEngineCompletionHandler"/> in <paramref name="services"/>' scope, plus intake's
    /// <see cref="IntakeEngineCompletionJobHandler"/> when it is registered only as its concrete type (a host that predates this map): intake's
    /// handler is always a claimant of its two operations, and is never counted twice.
    /// </summary>
    internal static IReadOnlyList<IEngineCompletionHandler> Resolve(IServiceProvider services)
    {
        var handlers = services.GetServices<IEngineCompletionHandler>().ToList();
        if (!handlers.Any(h => h is IntakeEngineCompletionJobHandler)
            && services.GetService<IntakeEngineCompletionJobHandler>() is { } intake)
        {
            handlers.Add(intake);
        }

        return handlers;
    }
}
