using System.Collections.Concurrent;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Invariants;

namespace Spaarke.Dataverse.Ip.Registration;

/// <summary>
/// The class rows (design items) already on a right, listed in <paramref name="table"/> (task 051): <c>null</c> when the list could not
/// be read, so the rule that asked fails closed. Same shape as the BFF's <c>IpClassDesignRules.Siblings</c>, which it adapts.
/// </summary>
public delegate Task<IReadOnlyList<Guid>?> IpClassDesignSiblings(string table, Guid rightId, CancellationToken ct);

/// <summary>
/// spaarke-ip-module-r1 task 029b (design-4043 §12 decisions 1 and 5), moved from the BFF to <c>Spaarke.Dataverse</c> in task 029f: the loaders of the <see cref="IpRuleFacts"/> the family,
/// identity and classification cores read, over the check's reader (the BFF passes the caller's, <see cref="IpRecordLookup"/>)
/// and the caller's filing-type list (<see cref="IpFilingTypeReader.FilingTypeSiblings"/>). Each read goes through the same
/// <see cref="IpFilingTypeReader"/> function the rules called before the move, and its read state travels in the value: a record that
/// does not exist is left out (absent), one the caller cannot read is <see cref="IpReadState.Unreadable"/>. Nothing is ever left
/// not-loaded, so the refusal codes are today's.
/// </summary>
/// <remarks>
/// <para><b>Same reads, same order.</b> <see cref="RunAsync"/> runs a staged core, loads each fact it asks for, and runs it again, so
/// the reads are the ones the rule made before the move, one at a time and in the same order; a core that asks again for a fact it
/// already has is a fault.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: <see cref="IpFilingTypeReader"/> reads and parses these records, and
/// <c>IpNumberingFactLoaders</c> (029a) loads the numbering facts app-only. Extension: the numbering loaders read app-only through
/// <c>IpNumberReads</c>, these read as the caller through the check's reader, and they wrap the existing read functions rather than
/// repeat them. Cost of doing nothing: the moved cores would have no BFF loader, so the BFF could not run them.</para>
/// <para>ADR-010: constructed per check, no DI registration. ADR-015: nothing here logs.</para>
/// </remarks>
public sealed class IpRuleFactLoaders
{
    private readonly IpRecordLookup? _read;
    private readonly IpFilingTypeReader.FilingTypeSiblings? _siblings;
    private readonly IpClassDesignSiblings? _classRows;
    private readonly IpFilingTypeReader.StoredFilingType? _storedType;
    // The loaders read through the reader they are given (the caller's on the BFF write path); the registry contract asks for a
    // context, which none of them reads. LoadAsync and RunAsync hand the one they were built with to each loader; a registry host
    // passes its own to every loader it calls, so it builds none here (task 029f: nothing in Spaarke.Dataverse.Ip builds a principal).
    private readonly InvariantWriteContext? _context;
    // Shared by the filing-type and siblings loaders; a registry host may run them in parallel (task 029e). Only reads are cached,
    // never a miss, and each loader still reads keys one at a time in their order, so the BFF's reads are unchanged.
    private readonly ConcurrentDictionary<Guid, IpFilingType> _filingTypes = new();
    private readonly Dictionary<ReferenceFactKind, IReferenceFactLoader> _loaders;

    /// <param name="read">The check's reader (<c>null</c>: none, so a check that needs one fails closed).</param>
    /// <param name="siblings">The filing-type list reader, for the one rule that lists rows.</param>
    /// <param name="classRows">The class-row (design-item) list reader, for the one-class and one-design rule.</param>
    /// <param name="context">The context <see cref="LoadAsync"/> and <see cref="RunAsync"/> call the loaders with; none of them reads it.
    /// A host that only takes <see cref="Loaders"/> (<see cref="IpInvariantRegistration.Loaders"/>) needs none.</param>
    /// <param name="storedType">Whether a parent that <paramref name="read"/> shows without a filing type has one stored
    /// (<see cref="IpFilingTypeReader.ReadParentRightAsync"/>). <c>null</c> only where <paramref name="read"/> is the application's.</param>
    public IpRuleFactLoaders(
        IpRecordLookup? read, IpFilingTypeReader.FilingTypeSiblings? siblings,
        IpClassDesignSiblings? classRows = null, InvariantWriteContext? context = null, IpFilingTypeReader.StoredFilingType? storedType = null)
    {
        _read = read;
        _siblings = siblings;
        _classRows = classRows;
        _context = context;
        _storedType = storedType;
        IReferenceFactLoader[] loaders =
        [
            new FilingTypeLoader(this), new DiscriminatorLoader(this), new OfficeLoader(this), new ParentLoader(this),
            new StageLoader(this), new SiblingsLoader(this), new RightIpTypeLoader(this), new LinkTypeLoader(this),
            new StageStatusLoader(this), new ClosedReasonLoader(this), new RightClassContextLoader(this), new ClassDesignRowsLoader(this),
            new FilingTypeCreatingActionLoader(this),
        ];
        _loaders = loaders.ToDictionary(l => l.Kind);
    }

    /// <summary>The loaders, one per <see cref="IpRuleFacts"/> kind.</summary>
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
    /// Runs the staged core <paramref name="plan"/> until it decides or derives, loading each fact it asks for and running it again.
    /// </summary>
    public async Task<IpRuleStep> RunAsync(Func<IReferenceSnapshot, IpRuleStep> plan, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var loaded = new Stacked();
        while (true)
        {
            var step = plan(loaded);
            if (step is not IpRuleStep.Pending pending)
                return step;
            if (pending.Facts.Count == 0 || pending.Facts.Any(loaded.Asked.Contains))
                throw new InvalidOperationException("An IP rule core asked again for a fact that was already loaded.");
            loaded.Add(pending.Facts, await LoadAsync(pending.Facts, ct).ConfigureAwait(false));
        }
    }

    private static IpCallerRead<T>? ToCaller<T>(IpRecordRead<T> read)
        where T : class => read.State switch
        {
            IpRecordReadState.Missing => null,
            IpRecordReadState.Read => IpCallerRead<T>.Of(read.Value),
            _ => IpCallerRead<T>.Unreadable,
        };

    private static IpCallerRead<string> CodeOf(IpRecordRead<string> read) => read.State switch
    {
        IpRecordReadState.Missing => IpCallerRead<string>.Missing,
        IpRecordReadState.Read => IpCallerRead<string>.Of(read.Value),
        _ => IpCallerRead<string>.Unreadable,
    };

    private sealed class Stacked : IReferenceSnapshot
    {
        private readonly List<IReferenceSnapshot> _layers = [];

        internal HashSet<ReferenceFactRequest> Asked { get; } = [];

        internal void Add(IEnumerable<ReferenceFactRequest> asked, IReferenceSnapshot layer)
        {
            Asked.UnionWith(asked);
            _layers.Add(layer);
        }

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

    // ── The loaders: one read per key, through the function the rule called before the move ─────────────────────────────

    private abstract class CallerLoader<TValue>(IpRuleFactLoaders owner) : ReferenceFactLoader<Guid, IpCallerRead<TValue>>
        where TValue : class
    {
        protected IpRuleFactLoaders Owner { get; } = owner;

        protected abstract Task<IpCallerRead<TValue>?> ReadOneAsync(Guid id, CancellationToken ct);

        protected sealed override async Task<IReadOnlyDictionary<Guid, IpCallerRead<TValue>>> LoadAsync(
            IReadOnlyCollection<Guid> keys, InvariantWriteContext context, CancellationToken ct)
        {
            var found = new Dictionary<Guid, IpCallerRead<TValue>>();
            foreach (var id in keys)
            {
                if (await ReadOneAsync(id, ct).ConfigureAwait(false) is { } value)
                    found[id] = value;
            }

            return found;
        }
    }

    private sealed class FilingTypeLoader(IpRuleFactLoaders owner) : CallerLoader<IpFilingType>(owner)
    {
        public override ReferenceFactKind<Guid, IpCallerRead<IpFilingType>> Kind => IpRuleFacts.FilingType;

        protected override async Task<IpCallerRead<IpFilingType>?> ReadOneAsync(Guid id, CancellationToken ct)
        {
            var read = await IpFilingTypeReader.ReadFilingTypeAsync(Owner._read, id, ct).ConfigureAwait(false);
            if (read.Value is { } filingType)
                Owner._filingTypes[id] = filingType;
            return ToCaller(read);
        }
    }

    private sealed class DiscriminatorLoader(IpRuleFactLoaders owner) : CallerLoader<IpRecordText>(owner)
    {
        public override ReferenceFactKind<Guid, IpCallerRead<IpRecordText>> Kind => IpRuleFacts.FilingTypeDiscriminator;

        protected override async Task<IpCallerRead<IpRecordText>?> ReadOneAsync(Guid id, CancellationToken ct)
        {
            var (state, row) = await IpFilingTypeReader.ReadRowAsync(Owner._read, IpNumbering.FilingTypeTable, id,
                [IpIdentityRules.FilingTypeDiscriminatorColumn], ct).ConfigureAwait(false);
            return state switch
            {
                IpRecordReadState.Missing => null,
                IpRecordReadState.Read => IpCallerRead<IpRecordText>.Of(
                    new IpRecordText(row!.GetAttributeValue<string>(IpIdentityRules.FilingTypeDiscriminatorColumn))),
                _ => IpCallerRead<IpRecordText>.Unreadable,
            };
        }
    }

    private sealed class OfficeLoader(IpRuleFactLoaders owner) : CallerLoader<IpOffice>(owner)
    {
        public override ReferenceFactKind<Guid, IpCallerRead<IpOffice>> Kind => IpRuleFacts.Office;

        protected override async Task<IpCallerRead<IpOffice>?> ReadOneAsync(Guid id, CancellationToken ct) =>
            ToCaller(await IpFilingTypeReader.ReadOfficeAsync(Owner._read, id, ct).ConfigureAwait(false));
    }

    private sealed class ParentLoader(IpRuleFactLoaders owner) : CallerLoader<IpParentFacts>(owner)
    {
        public override ReferenceFactKind<Guid, IpCallerRead<IpParentFacts>> Kind => IpRuleFacts.ParentRight;

        protected override async Task<IpCallerRead<IpParentFacts>?> ReadOneAsync(Guid id, CancellationToken ct)
        {
            var parent = await IpFilingTypeReader.ReadParentRightAsync(Owner._read, id, Owner._storedType, ct).ConfigureAwait(false);
            if (parent.State != IpRecordReadState.Read)
                return parent.State == IpRecordReadState.Missing ? null : IpCallerRead<IpParentFacts>.Unreadable;

            // The parent's filing type's code is read right after the parent, as before the move.
            var code = parent.Value!.FilingTypeId is { } filingType
                ? CodeOf(await IpFilingTypeReader.ReadFilingTypeCodeAsync(Owner._read, filingType, ct).ConfigureAwait(false))
                : IpCallerRead<string>.Of(null);
            return IpCallerRead<IpParentFacts>.Of(new IpParentFacts(parent.Value.FilingTypeId, parent.Value.OfficeId, code, parent.Value.FilingDate));
        }
    }

    private sealed class StageLoader(IpRuleFactLoaders owner) : CallerLoader<IpStageLifecycle>(owner)
    {
        public override ReferenceFactKind<Guid, IpCallerRead<IpStageLifecycle>> Kind => IpRuleFacts.Stage;

        protected override async Task<IpCallerRead<IpStageLifecycle>?> ReadOneAsync(Guid id, CancellationToken ct)
        {
            var (state, planned) = await IpFilingTypeReader.ReadIsPlannedAsync(Owner._read, id, ct).ConfigureAwait(false);
            return state switch
            {
                IpRecordReadState.Missing => null,
                IpRecordReadState.Read => IpCallerRead<IpStageLifecycle>.Of(new IpStageLifecycle(planned)),
                _ => IpCallerRead<IpStageLifecycle>.Unreadable,
            };
        }
    }

    private sealed class RightIpTypeLoader(IpRuleFactLoaders owner) : CallerLoader<IpRightIpType>(owner)
    {
        public override ReferenceFactKind<Guid, IpCallerRead<IpRightIpType>> Kind => IpRuleFacts.RightIpType;

        protected override async Task<IpCallerRead<IpRightIpType>?> ReadOneAsync(Guid id, CancellationToken ct)
        {
            var (state, row) = await IpFilingTypeReader.ReadRowAsync(Owner._read, IpNumbering.RightTable, id, [IpNumbering.IpTypeColumn], ct)
                .ConfigureAwait(false);
            return state switch
            {
                IpRecordReadState.Missing => null,
                IpRecordReadState.Read => IpCallerRead<IpRightIpType>.Of(
                    new IpRightIpType(IpFilingTypeReader.NumberOf(row!, IpNumbering.IpTypeColumn))),
                _ => IpCallerRead<IpRightIpType>.Unreadable,
            };
        }
    }

    private sealed class LinkTypeLoader(IpRuleFactLoaders owner) : CallerLoader<IpLinkTypeFacts>(owner)
    {
        public override ReferenceFactKind<Guid, IpCallerRead<IpLinkTypeFacts>> Kind => IpRuleFacts.LinkType;

        protected override async Task<IpCallerRead<IpLinkTypeFacts>?> ReadOneAsync(Guid id, CancellationToken ct)
        {
            var (state, row) = await IpFilingTypeReader.ReadRowAsync(Owner._read, IpLinks.LinkTypeTable, id,
                [IpLinks.LinkTypeCodeColumn, IpLinks.ApplicableTypesColumn], ct).ConfigureAwait(false);
            return state switch
            {
                IpRecordReadState.Missing => null,
                IpRecordReadState.Read => IpCallerRead<IpLinkTypeFacts>.Of(new IpLinkTypeFacts(
                    IpFilingTypeReader.TextOf(row!, IpLinks.LinkTypeCodeColumn), IpFilingTypeReader.ParseLinkApplicable(row!))),
                _ => IpCallerRead<IpLinkTypeFacts>.Unreadable,
            };
        }
    }

    private sealed class StageStatusLoader(IpRuleFactLoaders owner) : CallerLoader<IpStageFacts>(owner)
    {
        public override ReferenceFactKind<Guid, IpCallerRead<IpStageFacts>> Kind => IpRuleFacts.StageStatus;

        protected override async Task<IpCallerRead<IpStageFacts>?> ReadOneAsync(Guid id, CancellationToken ct)
        {
            var read = await IpFilingTypeReader.ReadStageAsync(Owner._read, id, ct).ConfigureAwait(false);
            return read.State switch
            {
                IpRecordReadState.Missing => null,
                IpRecordReadState.Read => IpCallerRead<IpStageFacts>.Of(read.Value!),
                _ => IpCallerRead<IpStageFacts>.Unreadable,
            };
        }
    }

    private sealed class ClosedReasonLoader(IpRuleFactLoaders owner) : CallerLoader<IpClosedReasonFacts>(owner)
    {
        public override ReferenceFactKind<Guid, IpCallerRead<IpClosedReasonFacts>> Kind => IpRuleFacts.ClosedReason;

        protected override async Task<IpCallerRead<IpClosedReasonFacts>?> ReadOneAsync(Guid id, CancellationToken ct)
        {
            var read = await IpFilingTypeReader.ReadClosedReasonAsync(Owner._read, id, ct).ConfigureAwait(false);
            return read.State switch
            {
                IpRecordReadState.Missing => null,
                IpRecordReadState.Read => IpCallerRead<IpClosedReasonFacts>.Of(read.Value!),
                _ => IpCallerRead<IpClosedReasonFacts>.Unreadable,
            };
        }
    }

    /// <summary>
    /// Task 051: the right a class row or design item sits on: its IP type, then its office (with the single-application flags) read
    /// right after it, so the office's read state travels in the right's fact (its key is a value of the right).
    /// </summary>
    private sealed class RightClassContextLoader(IpRuleFactLoaders owner) : CallerLoader<IpRightClassFacts>(owner)
    {
        public override ReferenceFactKind<Guid, IpCallerRead<IpRightClassFacts>> Kind => IpRuleFacts.RightClassContext;

        protected override async Task<IpCallerRead<IpRightClassFacts>?> ReadOneAsync(Guid id, CancellationToken ct)
        {
            var (state, row) = await IpFilingTypeReader.ReadRowAsync(Owner._read, IpNumbering.RightTable, id,
                [IpNumbering.IpTypeColumn, IpFilingTypeReader.LookupSelect(IpNumbering.OfficeColumn)], ct).ConfigureAwait(false);
            if (state != IpRecordReadState.Read)
                return state == IpRecordReadState.Missing ? null : IpCallerRead<IpRightClassFacts>.Unreadable;

            IpCallerRead<IpOffice>? office = null;
            if (IpFilingTypeReader.LookupOf(row!, IpNumbering.OfficeColumn) is { } officeId)
                office = ToCaller(await IpFilingTypeReader.ReadOfficeWithLimitsAsync(Owner._read, officeId, ct).ConfigureAwait(false))
                         ?? IpCallerRead<IpOffice>.Missing;
            return IpCallerRead<IpRightClassFacts>.Of(new IpRightClassFacts(IpFilingTypeReader.NumberOf(row!, IpNumbering.IpTypeColumn), office));
        }
    }

    /// <summary>
    /// Task 051: the class rows (design items) already on a right, listed through the caller's sibling reader. No reader, or a list
    /// that could not be read, is unreadable: the rule that asked then fails closed.
    /// </summary>
    private sealed class ClassDesignRowsLoader(IpRuleFactLoaders owner) : ReferenceFactLoader<IpClassDesignKey, IpCallerRead<IpClassDesignRows>>
    {
        public override ReferenceFactKind<IpClassDesignKey, IpCallerRead<IpClassDesignRows>> Kind => IpRuleFacts.ClassDesignRows;

        protected override async Task<IReadOnlyDictionary<IpClassDesignKey, IpCallerRead<IpClassDesignRows>>> LoadAsync(
            IReadOnlyCollection<IpClassDesignKey> keys, InvariantWriteContext context, CancellationToken ct)
        {
            var found = new Dictionary<IpClassDesignKey, IpCallerRead<IpClassDesignRows>>();
            foreach (var key in keys)
            {
                found[key] = owner._classRows is { } list && await list(key.Table, key.RightId, ct).ConfigureAwait(false) is { } ids
                    ? IpCallerRead<IpClassDesignRows>.Of(new IpClassDesignRows(ids))
                    : IpCallerRead<IpClassDesignRows>.Unreadable;
            }

            return found;
        }
    }
    /// <summary>
    /// DEF-40: a filing type's creating Action code, through the reader (the BFF's base-date rule reads the same column the same way). A
    /// reader's answer that lacks the column on a row with no columns at all (a caller who may not read it), or carries it as neither text
    /// nor null, is unreadable: the rule that asked fails closed. An app-only read leaves a null column out, so a row read with the column
    /// absent has no code (the rule refuses a missing code, never exempts it).
    /// </summary>
    private sealed class FilingTypeCreatingActionLoader(IpRuleFactLoaders owner) : CallerLoader<IpCreatingActionCode>(owner)
    {
        public override ReferenceFactKind<Guid, IpCallerRead<IpCreatingActionCode>> Kind => IpRuleFacts.FilingTypeCreatingAction;

        protected override async Task<IpCallerRead<IpCreatingActionCode>?> ReadOneAsync(Guid id, CancellationToken ct)
        {
            var (state, row) = await IpFilingTypeReader.ReadRowAsync(Owner._read, IpNumbering.FilingTypeTable, id,
                [IpBaseDateMap.CreatingActionCodeColumn], ct).ConfigureAwait(false);
            if (state != IpRecordReadState.Read)
                return state == IpRecordReadState.Missing ? null : IpCallerRead<IpCreatingActionCode>.Unreadable;

            return !row!.Attributes.TryGetValue(IpBaseDateMap.CreatingActionCodeColumn, out var value)
                ? IpCallerRead<IpCreatingActionCode>.Of(new IpCreatingActionCode(null))
                : value is null or string
                    ? IpCallerRead<IpCreatingActionCode>.Of(new IpCreatingActionCode(value as string))
                    : IpCallerRead<IpCreatingActionCode>.Unreadable;
        }
    }

    private sealed class SiblingsLoader(IpRuleFactLoaders owner) : CallerLoader<IReadOnlyList<IpFilingType>>(owner)
    {
        public override ReferenceFactKind<Guid, IpCallerRead<IReadOnlyList<IpFilingType>>> Kind => IpRuleFacts.FilingTypeSiblings;

        protected override async Task<IpCallerRead<IReadOnlyList<IpFilingType>>?> ReadOneAsync(Guid id, CancellationToken ct)
        {
            // The generic filing type's route and kind: the one the filing-type fact read (a host that asks for the list first reads it).
            if (!Owner._filingTypes.TryGetValue(id, out var filingType))
            {
                if ((await IpFilingTypeReader.ReadFilingTypeAsync(Owner._read, id, ct).ConfigureAwait(false)).Value is not { } read)
                    return IpCallerRead<IReadOnlyList<IpFilingType>>.Unreadable;
                Owner._filingTypes[id] = filingType = read;
            }

            if (filingType is not { IsGeneric: true, Route: { } route, FilingKind: { } kind })
                return IpCallerRead<IReadOnlyList<IpFilingType>>.Of([]);
            if (Owner._siblings is not { } list
                || await list(filingType.IpType, route, kind, ct).ConfigureAwait(false) is not { } found
                || IpFilingTypeReader.ParseLiveFilingTypes(found) is not { } parsed)
            {
                return IpCallerRead<IReadOnlyList<IpFilingType>>.Unreadable;
            }

            return IpCallerRead<IReadOnlyList<IpFilingType>>.Of(parsed);
        }
    }
}
