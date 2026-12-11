namespace Spaarke.Dataverse.Invariants;

/// <summary>
/// A kind of reference fact (contract <c>notes/invariant-registry-contract.md</c> §2.1 <c>IReferenceSnapshot</c>): a named,
/// typed lookup such as "a parent's secure flag by id" or "the IP numbers already held, by normalised number". The project that
/// owns the invariant declares the kind as a <c>static readonly</c> field; the snapshot keys on that instance (reference
/// identity), so two kinds never collide even if their names match.
/// </summary>
public abstract class ReferenceFactKind
{
    private protected ReferenceFactKind(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name;
    }

    /// <summary>The kind's name, for diagnostics and the loader registration.</summary>
    public string Name { get; }

    /// <inheritdoc />
    public override string ToString() => Name;
}

/// <summary>A typed fact kind: facts of type <typeparamref name="TValue"/> keyed by <typeparamref name="TKey"/>.</summary>
/// <typeparam name="TKey">The key, e.g. a record id or a normalised number.</typeparam>
/// <typeparam name="TValue">The fact.</typeparam>
public sealed class ReferenceFactKind<TKey, TValue> : ReferenceFactKind
    where TKey : notnull
{
    /// <param name="name">The kind's name.</param>
    /// <param name="keyComparer">How keys compare; the default comparer when null. A normalised-string key would pass
    /// <see cref="StringComparer.Ordinal"/>.</param>
    public ReferenceFactKind(string name, IEqualityComparer<TKey>? keyComparer = null)
        : base(name)
    {
        KeyComparer = keyComparer ?? EqualityComparer<TKey>.Default;
    }

    /// <summary>How keys of this kind compare.</summary>
    public IEqualityComparer<TKey> KeyComparer { get; }

    /// <summary>A request for this kind's fact about <paramref name="key"/> (<see cref="IRowInvariant.FactsNeeded"/>).</summary>
    public ReferenceFactRequest For(TKey key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return new ReferenceFactRequest(this, key);
    }
}

/// <summary>One fact an invariant needs for a row: a kind and a key. Built only by <see cref="ReferenceFactKind{TKey,TValue}.For"/>,
/// so the key always has the kind's key type.</summary>
public sealed record ReferenceFactRequest
{
    internal ReferenceFactRequest(ReferenceFactKind kind, object key)
    {
        Kind = kind;
        Key = key;
    }

    /// <summary>The fact kind.</summary>
    public ReferenceFactKind Kind { get; }

    /// <summary>The key, of the kind's key type.</summary>
    public object Key { get; }
}

/// <summary>What the snapshot knows about one key.</summary>
public enum FactState
{
    /// <summary>The host did not load this kind for this key. The invariant cannot decide and rejects (<c>…undecided</c>).</summary>
    NotLoaded,

    /// <summary>The host loaded this kind for this key and found nothing (e.g. no record holds this number).</summary>
    Absent,

    /// <summary>The host loaded this kind for this key and found <see cref="FactLookup{TValue}.Value"/>.</summary>
    Present,
}

/// <summary>
/// The answer to a snapshot lookup. The fact's value is readable only when <see cref="FactState.Present"/>: reading
/// <see cref="Value"/> in any other state throws, so an unloaded <c>bool</c> fact can never read as <c>false</c> and accept a
/// row (contract §2.2, fail closed). <c>default(FactLookup&lt;T&gt;)</c> is <see cref="FactState.NotLoaded"/>.
/// </summary>
/// <typeparam name="TValue">The fact type.</typeparam>
public readonly record struct FactLookup<TValue>
{
    private readonly TValue _value;

    private FactLookup(FactState state, TValue value)
    {
        State = state;
        _value = value;
    }

    /// <summary>The fact was not loaded.</summary>
    public static FactLookup<TValue> NotLoaded => default;

    /// <summary>The fact was loaded and does not exist.</summary>
    public static FactLookup<TValue> Absent => new(FactState.Absent, default!);

    /// <summary>The fact was loaded and is <paramref name="value"/>.</summary>
    public static FactLookup<TValue> Present(TValue value) => new(FactState.Present, value);

    /// <summary>Whether the fact was loaded, and if so whether it exists.</summary>
    public FactState State { get; }

    /// <summary>True when the host loaded this fact (present or absent), so an invariant may decide on it.</summary>
    public bool IsLoaded => State != FactState.NotLoaded;

    /// <summary>The fact.</summary>
    /// <exception cref="InvalidOperationException">The state is not <see cref="FactState.Present"/>.</exception>
    public TValue Value => State == FactState.Present
        ? _value
        : throw new InvalidOperationException($"The fact is {State}; check State before reading Value.");

    /// <summary>The fact, when <see cref="FactState.Present"/>.</summary>
    public bool TryGetValue(out TValue value)
    {
        value = State == FactState.Present ? _value : default!;
        return State == FactState.Present;
    }
}

/// <summary>
/// The read-only facts an invariant may read, loaded BEFORE the run and never during a check (contract §2.1, §2.2). Each host
/// fills it from its own reads: the BFF from Dataverse for one row; the onboarding job from Dataverse plus the batch's staged
/// rows. The invariant is the same; only the snapshot differs.
/// </summary>
public interface IReferenceSnapshot
{
    /// <summary>
    /// What the snapshot holds for <paramref name="key"/> of <paramref name="kind"/>: <see cref="FactState.NotLoaded"/> unless
    /// the host loaded that key of that kind.
    /// </summary>
    FactLookup<TValue> Lookup<TKey, TValue>(ReferenceFactKind<TKey, TValue> kind, TKey key)
        where TKey : notnull;
}

/// <summary>An immutable <see cref="IReferenceSnapshot"/>, built by <see cref="Builder"/>.</summary>
public sealed class ReferenceSnapshot : IReferenceSnapshot
{
    private readonly IReadOnlyDictionary<ReferenceFactKind, object> _facts;

    private ReferenceSnapshot(IReadOnlyDictionary<ReferenceFactKind, object> facts) => _facts = facts;

    /// <summary>A snapshot with nothing loaded: every lookup is <see cref="FactState.NotLoaded"/>.</summary>
    public static ReferenceSnapshot Empty { get; } = new(new Dictionary<ReferenceFactKind, object>());

    /// <inheritdoc />
    public FactLookup<TValue> Lookup<TKey, TValue>(ReferenceFactKind<TKey, TValue> kind, TKey key)
        where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(kind);
        ArgumentNullException.ThrowIfNull(key);
        return _facts.TryGetValue(kind, out var table)
               && ((IReadOnlyDictionary<TKey, FactLookup<TValue>>)table).TryGetValue(key, out var fact)
            ? fact
            : FactLookup<TValue>.NotLoaded;
    }

    /// <summary>Collects loaded facts, kind by kind, then builds the immutable snapshot.</summary>
    public sealed class Builder
    {
        private readonly Dictionary<ReferenceFactKind, object> _facts = [];
        private bool _built;

        /// <summary>
        /// Records the result of one set read: every key in <paramref name="requestedKeys"/> becomes
        /// <see cref="FactState.Present"/> with its value from <paramref name="found"/>, or <see cref="FactState.Absent"/> when
        /// <paramref name="found"/> has no entry for it. A key in <paramref name="found"/> that was not requested is ignored, so
        /// "loaded" always means "asked for and read". Keys compare by the kind's <see cref="ReferenceFactKind{TKey,TValue}.KeyComparer"/>.
        /// </summary>
        /// <exception cref="InvalidOperationException">A key already recorded for this kind gets a different answer (two loads
        /// disagree), or the snapshot was already built.</exception>
        public Builder AddLoaded<TKey, TValue>(
            ReferenceFactKind<TKey, TValue> kind,
            IEnumerable<TKey> requestedKeys,
            IReadOnlyDictionary<TKey, TValue> found)
            where TKey : notnull
        {
            ArgumentNullException.ThrowIfNull(kind);
            ArgumentNullException.ThrowIfNull(requestedKeys);
            ArgumentNullException.ThrowIfNull(found);
            if (_built)
            {
                throw new InvalidOperationException("The snapshot was already built.");
            }

            var foundByKindComparer = new Dictionary<TKey, TValue>(kind.KeyComparer);
            foreach (var (key, value) in found)
            {
                if (foundByKindComparer.TryGetValue(key, out var earlier) && !Equals(earlier, value))
                {
                    throw new InvalidOperationException(
                        $"A load of fact kind '{kind.Name}' returned two different facts for keys that compare equal.");
                }

                foundByKindComparer[key] = value;
            }

            if (!_facts.TryGetValue(kind, out var existing))
            {
                existing = new Dictionary<TKey, FactLookup<TValue>>(kind.KeyComparer);
                _facts.Add(kind, existing);
            }

            var table = (Dictionary<TKey, FactLookup<TValue>>)existing;
            foreach (var key in requestedKeys)
            {
                ArgumentNullException.ThrowIfNull(key, nameof(requestedKeys));
                var fact = foundByKindComparer.TryGetValue(key, out var value)
                    ? FactLookup<TValue>.Present(value)
                    : FactLookup<TValue>.Absent;
                if (table.TryGetValue(key, out var recorded) && !recorded.Equals(fact))
                {
                    throw new InvalidOperationException(
                        $"Two loads of fact kind '{kind.Name}' disagree about one key.");
                }

                table[key] = fact;
            }

            return this;
        }

        /// <summary>Builds the snapshot. The builder cannot be used afterwards.</summary>
        public ReferenceSnapshot Build()
        {
            if (_built)
            {
                throw new InvalidOperationException("The snapshot was already built.");
            }

            _built = true;
            return new ReferenceSnapshot(_facts.ToDictionary(pair => pair.Key, pair => pair.Value));
        }
    }
}

/// <summary>
/// Loads one fact kind for a whole chunk in one set read (task 015 "a chunk-level lookup delegate"; design §7.2 "one query per
/// chunk, not per row"). Each host registers its own loaders: the same kind may be loaded from Dataverse alone in the BFF and
/// from Dataverse plus the staged batch in the onboarding job. Implement <see cref="ReferenceFactLoader{TKey,TValue}"/>.
/// </summary>
/// <remarks>
/// One loader per kind per host: when a fact comes from two sources (Dataverse and the staged batch), the loader merges them
/// and returns one value per key. Two loads of the same key are compared with <see cref="object.Equals(object?, object?)"/> and
/// throw when they differ, so a fact type should have value equality (a record, or a value type); a list-valued fact built
/// twice reads as a disagreement and fails the chunk closed.
/// </remarks>
public interface IReferenceFactLoader
{
    /// <summary>The kind this loader fills.</summary>
    ReferenceFactKind Kind { get; }

    /// <summary>Loads <paramref name="keys"/> (of the kind's key type) and records them in <paramref name="snapshot"/>.</summary>
    Task LoadIntoAsync(
        IReadOnlyCollection<object> keys,
        InvariantWriteContext context,
        ReferenceSnapshot.Builder snapshot,
        CancellationToken ct);
}

/// <summary>The typed base for a fact loader: it receives distinct typed keys and returns the facts it found.</summary>
/// <typeparam name="TKey">The kind's key type.</typeparam>
/// <typeparam name="TValue">The kind's fact type.</typeparam>
public abstract class ReferenceFactLoader<TKey, TValue> : IReferenceFactLoader
    where TKey : notnull
{
    /// <summary>The kind this loader fills.</summary>
    public abstract ReferenceFactKind<TKey, TValue> Kind { get; }

    ReferenceFactKind IReferenceFactLoader.Kind => Kind;

    /// <summary>
    /// Reads the facts for <paramref name="keys"/> (distinct by the kind's comparer). Return an entry for each key found; a key
    /// with no entry is recorded as <see cref="FactState.Absent"/>. Throw if the read fails: a failed read must never look like
    /// "nothing found".
    /// </summary>
    protected abstract Task<IReadOnlyDictionary<TKey, TValue>> LoadAsync(
        IReadOnlyCollection<TKey> keys,
        InvariantWriteContext context,
        CancellationToken ct);

    async Task IReferenceFactLoader.LoadIntoAsync(
        IReadOnlyCollection<object> keys,
        InvariantWriteContext context,
        ReferenceSnapshot.Builder snapshot,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(snapshot);

        var typed = keys.Cast<TKey>().Distinct(Kind.KeyComparer).ToList();
        if (typed.Count == 0)
        {
            return;
        }

        var found = await LoadAsync(typed, context, ct).ConfigureAwait(false);
        snapshot.AddLoaded(Kind, typed, found ?? throw new InvalidOperationException(
            $"The loader for fact kind '{Kind.Name}' returned no result."));
    }
}
