namespace Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner;

/// <summary>
/// How a durable run's state is read from and written to its row's state column (<c>sprk_processingjob.sprk_stagestatus</c>), task 063b,
/// design <c>notes/task-063-design.md</c> §2.1. The state type owns its JSON; the codec only names its two functions and the column's
/// size cap, so the core writes exactly what the state's serializer writes.
/// </summary>
/// <typeparam name="TState">The run's state.</typeparam>
public interface IDurableRunStateCodec<TState>
    where TState : class, IDurableRunState
{
    /// <summary>The most characters the state column holds.</summary>
    int MaxLength { get; }

    /// <summary>Reads the stored state of run <paramref name="runId"/>; an empty column is a fresh state. A column of another shape throws.</summary>
    TState Parse(string? json, Guid runId);

    /// <summary>The stored form of run <paramref name="runId"/>'s state.</summary>
    /// <exception cref="InvalidOperationException">The stored form is longer than <see cref="MaxLength"/>; nothing is written.</exception>
    string Serialize(TState state, Guid runId);
}

/// <summary>
/// An <see cref="IDurableRunStateCodec{TState}"/> over the state type's own parse and serialize functions, with the size cap. Intake's
/// codec (task 063c) is <c>new DurableRunStateCodec&lt;IntakeRunState&gt;(IntakeRunState.Parse, (s, id) =&gt; s.Serialize(id), 20_000)</c>,
/// the functions and cap <c>IntakeRunStore</c> uses today.
/// </summary>
public sealed class DurableRunStateCodec<TState> : IDurableRunStateCodec<TState>
    where TState : class, IDurableRunState
{
    private readonly Func<string?, Guid, TState> _parse;
    private readonly Func<TState, Guid, string> _serialize;

    public DurableRunStateCodec(Func<string?, Guid, TState> parse, Func<TState, Guid, string> serialize, int maxLength)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxLength, 1);
        _parse = parse ?? throw new ArgumentNullException(nameof(parse));
        _serialize = serialize ?? throw new ArgumentNullException(nameof(serialize));
        MaxLength = maxLength;
    }

    /// <inheritdoc />
    public int MaxLength { get; }

    /// <inheritdoc />
    public TState Parse(string? json, Guid runId) => _parse(json, runId);

    /// <inheritdoc />
    public string Serialize(TState state, Guid runId)
    {
        ArgumentNullException.ThrowIfNull(state);
        var json = _serialize(state, runId);
        if (json.Length > MaxLength)
        {
            // The same refusal (and text) as IntakeRunStore's: a state that does not fit is never cut.
            throw new InvalidOperationException($"The run state is {json.Length} characters; the column holds {MaxLength}.");
        }

        return json;
    }
}
