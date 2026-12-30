using Spaarke.Rules.Plans;

namespace Sprk.Bff.Api.Services.Rules.Execution.Core;

/// <summary>How the registry answered for an intent kind.</summary>
internal enum OutcomeHandlerStatus
{
    /// <summary>A handler is registered.</summary>
    Available,

    /// <summary>The kind is in the closed set but its handler is not built yet (tasks 403 to 407) or is switched off
    /// (<see cref="IOutcomeHandler.IsEnabled"/>, task 405b): the intent is held, never guessed at.</summary>
    NotAvailable,

    /// <summary>The kind is not in the closed set: the plan is not one this build can apply, and the run fails (task 106).</summary>
    Unknown,
}

/// <summary>
/// The closed registry of outcome handlers (task 402; ADR-039 closed registries): one handler per <see cref="IntentKind"/>, keyed by the closed
/// kind set. A second handler for one kind, or a handler for a kind outside the set, is an error when the registry is built.
/// </summary>
internal sealed class OutcomeHandlerRegistry
{
    private readonly Dictionary<IntentKind, IOutcomeHandler> _handlers = [];
    private readonly HashSet<IntentKind> _kinds;

    public OutcomeHandlerRegistry(IEnumerable<IOutcomeHandler> handlers)
        : this(handlers, Enum.GetValues<IntentKind>())
    {
    }

    /// <summary>For tests: a registry over a given closed set.</summary>
    internal OutcomeHandlerRegistry(IEnumerable<IOutcomeHandler> handlers, IEnumerable<IntentKind> closedSet)
    {
        ArgumentNullException.ThrowIfNull(handlers);
        _kinds = [.. closedSet];
        foreach (var handler in handlers)
        {
            if (!_kinds.Contains(handler.Kind))
                throw new InvalidOperationException($"An outcome handler names the kind {handler.Kind}, which is not in the closed set.");
            if (!_handlers.TryAdd(handler.Kind, handler))
                throw new InvalidOperationException($"Two outcome handlers are registered for the kind {handler.Kind}.");
        }
    }

    /// <summary>The handler for <paramref name="kind"/>, or why there is none.</summary>
    internal (OutcomeHandlerStatus Status, IOutcomeHandler? Handler) Resolve(IntentKind kind)
    {
        if (!_kinds.Contains(kind))
            return (OutcomeHandlerStatus.Unknown, null);
        return _handlers.TryGetValue(kind, out var handler) && handler.IsEnabled
            ? (OutcomeHandlerStatus.Available, handler)
            : (OutcomeHandlerStatus.NotAvailable, null);
    }
}
