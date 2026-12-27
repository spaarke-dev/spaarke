using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse.Invariants;

namespace Spaarke.Dataverse.Ip.Registration;

/// <summary>
/// spaarke-ip-module-r1 task 029a (DEF-24; design-4043 §8 condition 2, §12 decision 5), moved from the BFF to <c>Spaarke.Dataverse</c> in task 029f: the loaders of the numbering facts
/// (<see cref="IpFacts"/>), over the allocator's app-only reads (<see cref="IpNumberReads"/>). They do the reads the allocator always
/// did, with the same queries, and decide nothing: the decisions are the shared cores' (<see cref="IpNumbering"/>). Onboarding's
/// job (task 070) loads its batch snapshot with the same loaders; the held-number loader is the "snapshot-filling
/// read" of design-4043 §8.
/// </summary>
/// <remarks>
/// <b>Component justification (CLAUDE.md §11).</b> Existing: the reads inside <c>IpReferenceNumberAllocator</c> and
/// <see cref="IpNumberSettings"/>. Extension: they are those reads, moved out of the decision so the decision can be shared; the
/// queries are unchanged. Cost of doing nothing: the numbering decision stays tied to the BFF's reads and onboarding's job would
/// need a second copy of it (ADR-002 one owner).
/// </remarks>
public sealed class IpNumberingFactLoaders
{
    /// <summary>The most numbers one sequence read looks at (one Dataverse page of one short column).</summary>
    public const int ScanLimit = 5000;

    // The context LoadAsync (and so PlanAsync, HeldAsync and HighestAsync) calls the loaders with; they read nothing from it (the reads
    // are app-only). A registry host passes its own to every loader it calls, so it builds none here (task 029f: nothing in
    // Spaarke.Dataverse.Ip builds a principal).
    private readonly InvariantWriteContext? _context;

    private readonly Dictionary<ReferenceFactKind, IReferenceFactLoader> _loaders;

    /// <param name="reads">The app-only reads.</param>
    /// <param name="now">"Now" for the clock fact (design-4043 §12 decision 3).</param>
    /// <param name="context">The context <see cref="LoadAsync"/> calls the loaders with; none of them reads it. A host that only takes
    /// <see cref="Loaders"/> (<see cref="IpInvariantRegistration.Loaders"/>) needs none.</param>
    public IpNumberingFactLoaders(IpNumberReads reads, DateTimeOffset now, InvariantWriteContext? context = null)
    {
        ArgumentNullException.ThrowIfNull(reads);
        _context = context;
        IReferenceFactLoader[] loaders =
        [
            new SettingLoader(reads), new ClockLoader(now), new RecordTextLoader(reads),
            new SequenceHighestLoader(reads), new HeldNumberLoader(reads),
        ];
        _loaders = loaders.ToDictionary(l => l.Kind);
    }

    /// <summary>The loaders, one per numbering fact kind (task 029e: the registry host loads them with the others).</summary>
    public IReadOnlyCollection<IReferenceFactLoader> Loaders => _loaders.Values;

    /// <summary>Loads <paramref name="facts"/> into a snapshot of their own, one loader call per kind, in the order given.</summary>
    public async Task<IReferenceSnapshot> LoadAsync(IReadOnlyList<ReferenceFactRequest> facts, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var context = _context ?? throw new InvalidOperationException(
            "These loaders were built without a write context: pass one to run them here, or call each loader with the host's own.");
        var builder = new ReferenceSnapshot.Builder();
        foreach (var kind in facts.Select(f => f.Kind).Distinct())
        {
            var keys = facts.Where(f => f.Kind == kind).Select(f => f.Key).ToList();
            await _loaders[kind].LoadIntoAsync(keys, context, builder, ct).ConfigureAwait(false);
        }

        return builder.Build();
    }

    /// <summary>
    /// Runs <see cref="IpNumbering.Plan"/>, loading each fact it asks for and running it again, so the reads are the ones the
    /// allocator made before the move, in the same order. A plan that asks again for a fact already loaded is a fault.
    /// </summary>
    public async Task<IpNumberingStep> PlanAsync(IpNumberingInput input, CancellationToken ct)
    {
        var loaded = new Stacked();
        while (true)
        {
            var step = IpNumbering.Plan(input, loaded);
            if (step is not IpNumberingStep.Pending pending)
                return step;
            if (pending.Facts.Count == 0 || pending.Facts.Any(loaded.Holds))
                throw new InvalidOperationException("The numbering plan asked again for a fact that was already loaded.");
            loaded.Add(await LoadAsync(pending.Facts, ct).ConfigureAwait(false));
        }
    }

    /// <summary>The held-number fact for <paramref name="norm"/> in <paramref name="table"/> (the snapshot-filling read).</summary>
    public async Task<FactLookup<IpHeldNumber>> HeldAsync(string table, string norm, CancellationToken ct)
    {
        var key = new IpHeldNumberKey(table, norm);
        var snapshot = await LoadAsync([IpFacts.HeldNumber.For(key)], ct).ConfigureAwait(false);
        return snapshot.Lookup(IpFacts.HeldNumber, key);
    }

    /// <summary>The highest sequence <paramref name="scope"/> holds now (read again on every call: a retry re-reads).</summary>
    public async Task<long> HighestAsync(IpSequenceScope scope, CancellationToken ct)
    {
        var snapshot = await LoadAsync([IpFacts.SequenceHighest.For(scope)], ct).ConfigureAwait(false);
        return snapshot.Lookup(IpFacts.SequenceHighest, scope).TryGetValue(out var highest)
            ? highest.Highest
            : throw new InvalidOperationException("The sequence read returned no answer.");
    }

    /// <summary>The snapshots loaded so far, read in turn (each key is loaded once).</summary>
    private sealed class Stacked : IReferenceSnapshot
    {
        private readonly List<IReferenceSnapshot> _layers = [];

        internal void Add(IReferenceSnapshot layer) => _layers.Add(layer);

        internal bool Holds(ReferenceFactRequest request) =>
            _layers.Count > 0 && request.Kind switch
            {
                ReferenceFactKind<string, IpNumberingSetting> k => Lookup(k, (string)request.Key).IsLoaded,
                ReferenceFactKind<string, IpClock> k => Lookup(k, (string)request.Key).IsLoaded,
                ReferenceFactKind<IpRecordColumn, IpRecordText> k => Lookup(k, (IpRecordColumn)request.Key).IsLoaded,
                _ => false,
            };

        public FactLookup<TValue> Lookup<TKey, TValue>(ReferenceFactKind<TKey, TValue> kind, TKey key)
            where TKey : notnull
        {
            foreach (var layer in _layers)
            {
                var fact = layer.Lookup(kind, key);
                if (fact.IsLoaded)
                    return fact;
            }

            return FactLookup<TValue>.NotLoaded;
        }
    }

    // ── The loaders ──────────────────────────────────────────────────────────────────────────────────────────────────

    private sealed class SettingLoader(IpNumberReads reads) : ReferenceFactLoader<string, IpNumberingSetting>
    {
        public override ReferenceFactKind<string, IpNumberingSetting> Kind => IpFacts.NumberingSetting;

        protected override async Task<IReadOnlyDictionary<string, IpNumberingSetting>> LoadAsync(
            IReadOnlyCollection<string> keys, InvariantWriteContext context, CancellationToken ct)
        {
            var found = new Dictionary<string, IpNumberingSetting>(StringComparer.Ordinal);
            if (keys.Contains(IpFacts.FamilyNumberingSettingKey, StringComparer.Ordinal))
            {
                var setting = await IpNumberSettings.ReadAsync(reads, ct).ConfigureAwait(false);
                found[IpFacts.FamilyNumberingSettingKey] = new IpNumberingSetting(setting.Pattern, setting.Error);
            }

            return found;
        }
    }

    private sealed class ClockLoader(DateTimeOffset now) : ReferenceFactLoader<string, IpClock>
    {
        public override ReferenceFactKind<string, IpClock> Kind => IpFacts.Clock;

        protected override Task<IReadOnlyDictionary<string, IpClock>> LoadAsync(
            IReadOnlyCollection<string> keys, InvariantWriteContext context, CancellationToken ct) =>
            Task.FromResult<IReadOnlyDictionary<string, IpClock>>(keys.ToDictionary(k => k, _ => new IpClock(now), StringComparer.Ordinal));
    }

    /// <summary>One by-id read per record, with the record's requested columns in the order asked.</summary>
    private sealed class RecordTextLoader(IpNumberReads reads) : ReferenceFactLoader<IpRecordColumn, IpRecordText>
    {
        public override ReferenceFactKind<IpRecordColumn, IpRecordText> Kind => IpFacts.RecordText;

        protected override async Task<IReadOnlyDictionary<IpRecordColumn, IpRecordText>> LoadAsync(
            IReadOnlyCollection<IpRecordColumn> keys, InvariantWriteContext context, CancellationToken ct)
        {
            var found = new Dictionary<IpRecordColumn, IpRecordText>();
            foreach (var record in keys.GroupBy(k => (k.Table, k.Id)))
            {
                var columns = record.Select(k => k.Column).ToArray();
                var row = await reads.Record(record.Key.Table, record.Key.Id, columns, ct).ConfigureAwait(false);
                if (row is null)
                    continue;
                foreach (var key in record)
                    found[key] = new IpRecordText(row.GetAttributeValue<string>(key.Column));
            }

            return found;
        }
    }

    /// <summary>The sequence scan the allocator always made: at most <see cref="ScanLimit"/> numbers.</summary>
    private sealed class SequenceHighestLoader(IpNumberReads reads) : ReferenceFactLoader<IpSequenceScope, IpSequenceHighest>
    {
        public override ReferenceFactKind<IpSequenceScope, IpSequenceHighest> Kind => IpFacts.SequenceHighest;

        protected override async Task<IReadOnlyDictionary<IpSequenceScope, IpSequenceHighest>> LoadAsync(
            IReadOnlyCollection<IpSequenceScope> keys, InvariantWriteContext context, CancellationToken ct)
        {
            var found = new Dictionary<IpSequenceScope, IpSequenceHighest>();
            foreach (var scope in keys)
            {
                var query = new QueryExpression(scope.Table)
                {
                    ColumnSet = new ColumnSet(IpNumbering.NumberColumn),
                    TopCount = ScanLimit,
                };
                switch (scope.Filter)
                {
                    case IpSequenceFilter.Client:
                        query.Criteria.AddCondition(IpNumbering.ClientColumn, ConditionOperator.Equal, scope.ClientId!.Value);
                        break;
                    case IpSequenceFilter.IpType:
                        query.Criteria.AddCondition(IpNumbering.IpTypeColumn, ConditionOperator.Equal, (int)scope.IpType!.Value);
                        break;
                    case IpSequenceFilter.FamilyAndOffice:
                        query.Criteria.AddCondition(IpNumbering.FamilyColumn, ConditionOperator.Equal, scope.FamilyId!.Value);
                        if (scope.OfficeId is { } office)
                            query.Criteria.AddCondition(IpNumbering.OfficeColumn, ConditionOperator.Equal, office);
                        else
                            query.Criteria.AddCondition(IpNumbering.OfficeColumn, ConditionOperator.Null);
                        break;
                }

                if (scope.Filter != IpSequenceFilter.FamilyAndOffice)
                {
                    // A family sequence: a prefix filter when the pattern starts with fixed text, highest first (task 024).
                    if (scope.LeadingLiteral.Length > 0)
                        query.Criteria.AddCondition(IpNumbering.NumberColumn, ConditionOperator.BeginsWith, scope.LeadingLiteral);
                    query.AddOrder(IpNumbering.NumberColumn, OrderType.Descending);
                }

                var rows = await reads.Query(query, ct).ConfigureAwait(false);
                var numbers = rows?.Entities.Select(e => e.GetAttributeValue<string>(IpNumbering.NumberColumn)) ?? [];
                found[scope] = new IpSequenceHighest(IpNumbering.HighestOf(numbers, scope));
            }

            return found;
        }
    }

    /// <summary>
    /// Which of the asked numbers a row of their table holds. One number: the allocator's one-row query (task 024). Several (a
    /// batch): one <c>in</c> query per table and chunk. The alternate key is per table, so the scope is the table, not a family.
    /// </summary>
    private sealed class HeldNumberLoader(IpNumberReads reads) : ReferenceFactLoader<IpHeldNumberKey, IpHeldNumber>
    {
        private const int Chunk = 200;

        public override ReferenceFactKind<IpHeldNumberKey, IpHeldNumber> Kind => IpFacts.HeldNumber;

        protected override async Task<IReadOnlyDictionary<IpHeldNumberKey, IpHeldNumber>> LoadAsync(
            IReadOnlyCollection<IpHeldNumberKey> keys, InvariantWriteContext context, CancellationToken ct)
        {
            var found = new Dictionary<IpHeldNumberKey, IpHeldNumber>();
            foreach (var table in keys.GroupBy(k => k.Table))
            {
                foreach (var chunk in table.Chunk(Chunk))
                {
                    var query = new QueryExpression(table.Key) { ColumnSet = new ColumnSet(IpNumbering.NormColumn) };
                    if (chunk.Length == 1)
                    {
                        query.TopCount = 1;
                        query.Criteria.AddCondition(IpNumbering.NormColumn, ConditionOperator.Equal, chunk[0].Norm);
                    }
                    else
                    {
                        query.Criteria.AddCondition(IpNumbering.NormColumn, ConditionOperator.In, chunk.Select(k => (object)k.Norm).ToArray());
                    }

                    var rows = await reads.Query(query, ct).ConfigureAwait(false);
                    foreach (var row in rows?.Entities ?? Enumerable.Empty<Entity>())
                    {
                        if (chunk.Length == 1)
                        {
                            found[chunk[0]] = new IpHeldNumber(row.Id);
                            break;
                        }

                        if (row.GetAttributeValue<string>(IpNumbering.NormColumn) is { } norm)
                            found.TryAdd(new IpHeldNumberKey(table.Key, norm), new IpHeldNumber(row.Id));
                    }
                }
            }

            return found;
        }
    }
}
