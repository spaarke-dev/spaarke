using System.Text.Json;
using System.Text.Json.Serialization;
using Sprk.Bff.Api.Services.Ai.PublicContracts;

namespace Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner;

/// <summary>
/// The stored state of a workflow run over documents (design <c>notes/task-063-design.md</c> §2.1), version 1: what the runner core needs
/// (<see cref="IDurableRunState"/>), who started the run, its documents, a hash of its arguments and when its cancel was asked for. Ids,
/// codes, step names and references only; nothing else is stored.
/// </summary>
/// <remarks>
/// <para><b>Fixed at create</b>: <see cref="StartedBy"/> and <see cref="DocumentIds"/>. <b>A step's result</b> enters only through
/// <see cref="RecordResult"/>, which takes a <see cref="DurableRunResultPointer"/> and nothing else, whoever records it.</para>
/// <para><b>A column of another shape</b> (another writer's row, another version) reads as <see cref="IsUnreadable"/>, so the handler can
/// refuse the row by its own columns first; it is never written back (<see cref="Serialize"/> throws).</para>
/// <para>§11: <i>Existing</i> - <c>IntakeRunState</c>, whose stages, doors and harness results belong to a service request. <i>Extension</i> -
/// that state's stored form is pinned and no workflow step fits its stages. <i>Cost of doing nothing</i> - a workflow's run has nowhere to
/// keep a completed step, so no workflow resumes.</para>
/// </remarks>
public sealed class DurableRunState : IDurableRunState
{
    /// <summary>The version this code writes, and the only one it reads.</summary>
    public const int CurrentVersion = 1;

    /// <summary>The most documents one run covers.</summary>
    public const int MaxDocuments = 10;

    /// <summary>The most characters of a stored state: what the column holds on every environment.</summary>
    public const int MaxLength = 10_000;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly Guid _runId;
    private readonly List<string> _completed = [];
    private readonly Dictionary<string, StepResultReference> _results = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _attempts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _markers = new(StringComparer.Ordinal);
    private DurableRunClaim? _claim;
    private DurableRunHold? _held;
    private DurableRunAwaiting? _awaiting;

    /// <summary>The state of a new run <paramref name="runId"/>.</summary>
    public DurableRunState(Guid runId, Guid startedBy, IReadOnlyList<Guid> documentIds)
    {
        ArgumentNullException.ThrowIfNull(documentIds);
        _runId = runId;
        StartedBy = startedBy;
        DocumentIds = [.. documentIds];
    }

    /// <summary>How the runner core reads and writes this state.</summary>
    public static IDurableRunStateCodec<DurableRunState> Codec { get; } =
        new DurableRunStateCodec<DurableRunState>(Parse, (state, runId) => state.Serialize(runId), MaxLength);

    /// <summary>The <c>systemuser</c> who started the run.</summary>
    public Guid StartedBy { get; }

    /// <summary>Every document the run covers, in the order it was started with.</summary>
    public IReadOnlyList<Guid> DocumentIds { get; }

    /// <summary>The hash of the run's arguments, set at their first read (<see cref="BindArguments"/>); null before it, or with no arguments.</summary>
    public string? ArgumentsHash { get; private set; }

    /// <summary>When the run's cancel was asked for; null when it was not. Checked between steps.</summary>
    public DateTimeOffset? CancelRequestedOn { get; set; }

    /// <summary>The stored column could not be read as this state.</summary>
    public bool IsUnreadable { get; private init; }

    /// <summary>The stored results by step; a step that completed with nothing to store has none.</summary>
    public IReadOnlyDictionary<string, StepResultReference> Results => _results;

    /// <summary>The steps whose work is done, in the order they completed.</summary>
    public IReadOnlyList<string> Completed => _completed;

    /// <summary>The wait, or the external step about to start; null when there is none.</summary>
    public DurableRunAwaiting? Awaiting => _awaiting;

    /// <summary>Why the run is held; null when it is not.</summary>
    public DurableRunHold? Held => _held;

    /// <summary>Whether <paramref name="documentIds"/> can be a run's documents: 1 to <see cref="MaxDocuments"/>, each an id, none twice.</summary>
    public static bool AreAccepted(IReadOnlyList<Guid>? documentIds) =>
        documentIds is { Count: > 0 and <= MaxDocuments } && !documentIds.Contains(Guid.Empty) && documentIds.Distinct().Count() == documentIds.Count;

    /// <summary>The stored state is one a run can go on from: a starter, an accepted document list and accepted result references.</summary>
    public bool IsSound =>
        !IsUnreadable && StartedBy != Guid.Empty && AreAccepted(DocumentIds)
        && _results.All(r => DurableRunResultPointer.Accepts(_runId, r.Key, r.Value, DocumentIds));

    /// <summary>Whether <paramref name="step"/> is done.</summary>
    public bool IsCompleted(string step) => _completed.Contains(step, StringComparer.Ordinal);

    /// <summary>
    /// Marks <paramref name="step"/> done, with its result when it has one, and ends the wait on it. A step that is done already keeps what
    /// it has.
    /// </summary>
    /// <exception cref="DurableRunResultRefusedException">The result is not an accepted reference; the state is unchanged.</exception>
    public void RecordResult(string step, StepResultReference? result)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(step);
        if (IsCompleted(step))
        {
            return;
        }

        if (result is not null)
        {
            if (!DurableRunResultPointer.Accepts(_runId, step, result, DocumentIds))
            {
                throw new DurableRunResultRefusedException();
            }

            _results[step] = result;
        }

        _completed.Add(step);
        if (_awaiting?.Step == step)
        {
            _awaiting = null;
        }
    }

    /// <summary>
    /// Marks <paramref name="step"/> as about to start outside the run and returns the attempt it starts under: the first is 1, a start that
    /// was marked but not recorded as sent keeps its number, and a start after an ended wait takes the next one.
    /// </summary>
    public int BeginExternalStep(string step, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(step);
        var last = _attempts.GetValueOrDefault(step);
        if (last > 0 && _awaiting is { Dispatched: false } awaiting && awaiting.Step == step)
        {
            return last;
        }

        _attempts[step] = last + 1;
        _awaiting = new DurableRunAwaiting(step, now);
        return last + 1;
    }

    /// <summary>The attempt <paramref name="step"/> runs under; 1 for a step that never starts anything outside the run.</summary>
    public int AttemptOf(string step) => _attempts.TryGetValue(step, out var attempt) ? attempt : 1;

    /// <summary>The wait on <paramref name="step"/> has begun: what it waits for was sent.</summary>
    public void MarkWaiting(string step, DateTimeOffset now)
    {
        if (!IsCompleted(step))
        {
            _awaiting = new DurableRunAwaiting(step, _awaiting?.Step == step ? _awaiting.Since : now, Dispatched: true);
        }
    }

    /// <summary>The run waits for nothing any more.</summary>
    public void EndWait() => _awaiting = null;

    /// <summary>Holds the run for an administrator.</summary>
    public void Hold(DurableRunHold hold) => _held = hold;

    /// <summary>Keeps the hash of the run's arguments when none is kept yet.</summary>
    public void BindArguments(string? hash) => ArgumentsHash ??= hash;

    /// <summary>Whether <paramref name="text"/> has the id of one of the run's documents in it.</summary>
    public bool MentionsDocument(string text) => DocumentIds.Any(id =>
        text.Contains(id.ToString("D"), StringComparison.OrdinalIgnoreCase) || text.Contains(id.ToString("N"), StringComparison.OrdinalIgnoreCase));

    /// <summary>Reads the stored state of run <paramref name="runId"/>. Never throws: another shape is <see cref="IsUnreadable"/>.</summary>
    public static DurableRunState Parse(string? json, Guid runId)
    {
        Stored? stored = null;
        try
        {
            stored = string.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize<Stored>(json, Json);
        }
        catch (JsonException)
        {
            // Another shape: unreadable, below.
        }

        if (stored is not { Version: CurrentVersion } || stored.Results?.Values.Any(r => r is null) == true)
        {
            return new DurableRunState(runId, Guid.Empty, []) { IsUnreadable = true };
        }

        var state = new DurableRunState(runId, stored.StartedBy, stored.DocumentIds ?? [])
        {
            ArgumentsHash = stored.ArgumentsHash,
            CancelRequestedOn = stored.CancelRequestedOn,
            _claim = stored.Claim,
            _held = stored.Held,
            _awaiting = stored.Awaiting,
        };
        state._completed.AddRange(stored.Completed ?? []);
        Copy(stored.Results, state._results);
        Copy(stored.Attempts, state._attempts);
        Copy(stored.Markers, state._markers);
        return state;
    }

    /// <summary>The stored form of run <paramref name="runId"/>'s state.</summary>
    /// <exception cref="InvalidOperationException">The state was not readable, or is another run's: nothing may be written over it.</exception>
    public string Serialize(Guid runId)
    {
        if (IsUnreadable || runId != _runId)
        {
            throw new InvalidOperationException("The run state is not one that can be written.");
        }

        return JsonSerializer.Serialize(
            new Stored
            {
                Version = CurrentVersion,
                StartedBy = StartedBy,
                DocumentIds = DocumentIds,
                ArgumentsHash = ArgumentsHash,
                CancelRequestedOn = CancelRequestedOn,
                Claim = _claim,
                Held = _held,
                Awaiting = _awaiting,
                Completed = NullWhenEmpty(_completed),
                Results = NullWhenEmpty(_results),
                Attempts = NullWhenEmpty(_attempts),
                Markers = NullWhenEmpty(_markers),
            },
            Json);
    }

    DurableRunClaim? IDurableRunState.Claim
    {
        get => _claim;
        set => _claim = value;
    }

    DurableRunHold? IDurableRunState.Held
    {
        get => _held;
        set => _held = value;
    }

    DurableRunAwaiting? IDurableRunState.Awaiting
    {
        get => _awaiting;
        set => _awaiting = value;
    }

    IDictionary<string, string> IDurableRunState.Markers => _markers;

    IReadOnlyCollection<string> IDurableRunState.Steps => _completed;

    IReadOnlyDictionary<string, int> IDurableRunState.DispatchAttempts => _attempts;

    bool IDurableRunState.HasStepResult(string step) => IsCompleted(step);

    private static T? NullWhenEmpty<T>(T items)
        where T : class, System.Collections.ICollection => items.Count == 0 ? null : items;

    private static void Copy<T>(IReadOnlyDictionary<string, T>? from, Dictionary<string, T> to)
    {
        foreach (var (key, value) in from ?? new Dictionary<string, T>())
        {
            to[key] = value;
        }
    }

    /// <summary>The stored JSON, member for member.</summary>
    private sealed record Stored
    {
        public int Version { get; init; }
        public Guid StartedBy { get; init; }
        public IReadOnlyList<Guid>? DocumentIds { get; init; }
        public string? ArgumentsHash { get; init; }
        public DateTimeOffset? CancelRequestedOn { get; init; }
        public DurableRunClaim? Claim { get; init; }
        public DurableRunHold? Held { get; init; }
        public DurableRunAwaiting? Awaiting { get; init; }
        public IReadOnlyList<string>? Completed { get; init; }
        public IReadOnlyDictionary<string, StepResultReference>? Results { get; init; }
        public IReadOnlyDictionary<string, int>? Attempts { get; init; }
        public IReadOnlyDictionary<string, string>? Markers { get; init; }
    }
}
