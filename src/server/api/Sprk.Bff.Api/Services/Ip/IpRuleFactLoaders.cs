using System.Collections.Concurrent;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 029b (design-4043 §12 decisions 1 and 5): the BFF's loaders of the <see cref="IpRuleFacts"/> the family,
/// identity and classification cores read, over the check's reader (the caller's, <see cref="InvoiceFamilyCoreRecordGuard.RecordLookup"/>)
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
internal sealed class IpRuleFactLoaders
{
    // The loaders read through the reader they are given (the caller's on the write path); the registry contract asks for a
    // context, which none of them reads.
    private static readonly InvariantWriteContext WritePath =
        new(new InvariantPrincipal.SystemPrincipal("ip-write-path"), correlationId: null);

    private readonly InvoiceFamilyCoreRecordGuard.RecordLookup? _read;
    private readonly IpFilingTypeReader.FilingTypeSiblings? _siblings;
    private readonly IpClassDesignRules.Siblings? _classRows;
    // Shared by the filing-type and siblings loaders; a registry host may run them in parallel (task 029e). Only reads are cached,
    // never a miss, and each loader still reads keys one at a time in their order, so the BFF's reads are unchanged.
    private readonly ConcurrentDictionary<Guid, IpFilingType> _filingTypes = new();
    private readonly Dictionary<ReferenceFactKind, IReferenceFactLoader> _loaders;

    internal IpRuleFactLoaders(
        InvoiceFamilyCoreRecordGuard.RecordLookup? read, IpFilingTypeReader.FilingTypeSiblings? siblings,
        IpClassDesignRules.Siblings? classRows = null)
    {
        _read = read;
        _siblings = siblings;
        _classRows = classRows;
        IReferenceFactLoader[] loaders =
        [
            new FilingTypeLoader(this), new DiscriminatorLoader(this), new OfficeLoader(this), new ParentLoader(this),
            new StageLoader(this), new SiblingsLoader(this), new RightIpTypeLoader(this), new LinkTypeLoader(this),
            new StageStatusLoader(this), new ClosedReasonLoader(this), new RightClassContextLoader(this), new ClassDesignRowsLoader(this),
        ];
        _loaders = loaders.ToDictionary(l => l.Kind);
    }

    /// <summary>The loaders, one per <see cref="IpRuleFacts"/> kind.</summary>
    internal IReadOnlyCollection<IReferenceFactLoader> Loaders => _loaders.Values;

    /// <summary>Loads <paramref name="facts"/> into a snapshot of their own, one loader call per kind, in the order given.</summary>
    internal async Task<IReferenceSnapshot> LoadAsync(IReadOnlyList<ReferenceFactRequest> facts, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var builder = new ReferenceSnapshot.Builder();
        foreach (var kind in facts.Select(f => f.Kind).Distinct())
        {
            var keys = facts.Where(f => f.Kind == kind).Select(f => f.Key).ToList();
            await _loaders[kind].LoadIntoAsync(keys, WritePath, builder, ct).ConfigureAwait(false);
        }

        return builder.Build();
    }

    /// <summary>
    /// Runs the staged core <paramref name="plan"/> until it decides or derives, loading each fact it asks for and running it again.
    /// </summary>
    internal async Task<IpRuleStep> RunAsync(Func<IReferenceSnapshot, IpRuleStep> plan, CancellationToken ct)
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

    /// <summary>The pre-write result of a decided step (today's refusals: not-found, undecided or refused, with the core's code).</summary>
    internal static PreWriteResult ToResult(IpRuleStep step) => step switch
    {
        IpRuleStep.Decided decided => ToResult(decided.Finding),
        _ => throw new InvalidOperationException($"An IP rule core ended at {step.GetType().Name}, not at a decision."),
    };

    /// <summary>The pre-write result of <paramref name="finding"/> (<c>null</c> admits).</summary>
    internal static PreWriteResult ToResult(IpFinding? finding) =>
        ToRefusal(finding) is { } refusal ? PreWriteResult.Refuse(refusal) : PreWriteResult.Admit;

    /// <summary>The pre-write refusal of <paramref name="finding"/>; <c>null</c> when there is none.</summary>
    internal static PreWriteRefusal? ToRefusal(IpFinding? finding) => finding switch
    {
        null => null,
        { Kind: IpFindingKind.NotFound } => PreWriteRefusal.NotFound(),
        { Kind: IpFindingKind.Undecided } => PreWriteRefusal.Undecided(finding.Code, finding.Detail),
        _ => PreWriteRefusal.Refused(finding.Code, finding.Detail),
    };

    private static IpCallerRead<T>? ToCaller<T>(IpRecordRead<T> read)
        where T : class => read.State switch
        {
            IpRuleRow.ReadState.Missing => null,
            IpRuleRow.ReadState.Read => IpCallerRead<T>.Of(read.Value),
            _ => IpCallerRead<T>.Unreadable,
        };

    private static IpCallerRead<string> CodeOf(IpRecordRead<string> read) => read.State switch
    {
        IpRuleRow.ReadState.Missing => IpCallerRead<string>.Missing,
        IpRuleRow.ReadState.Read => IpCallerRead<string>.Of(read.Value),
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
            var (state, row) = await IpRuleRow.ReadAsync(Owner._read, IpNumbering.FilingTypeTable, id,
                [IpIdentityRules.FilingTypeDiscriminatorColumn], ct).ConfigureAwait(false);
            return state switch
            {
                IpRuleRow.ReadState.Missing => null,
                IpRuleRow.ReadState.Read => IpCallerRead<IpRecordText>.Of(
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
            var parent = await IpFilingTypeReader.ReadParentRightAsync(Owner._read, id, ct).ConfigureAwait(false);
            if (parent.State != IpRuleRow.ReadState.Read)
                return parent.State == IpRuleRow.ReadState.Missing ? null : IpCallerRead<IpParentFacts>.Unreadable;

            // The parent's filing type's code is read right after the parent, as before the move.
            var code = parent.Value!.FilingTypeId is { } filingType
                ? CodeOf(await IpFilingTypeReader.ReadFilingTypeCodeAsync(Owner._read, filingType, ct).ConfigureAwait(false))
                : IpCallerRead<string>.Of(null);
            return IpCallerRead<IpParentFacts>.Of(new IpParentFacts(parent.Value.FilingTypeId, parent.Value.OfficeId, code));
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
                IpRuleRow.ReadState.Missing => null,
                IpRuleRow.ReadState.Read => IpCallerRead<IpStageLifecycle>.Of(new IpStageLifecycle(planned)),
                _ => IpCallerRead<IpStageLifecycle>.Unreadable,
            };
        }
    }

    private sealed class RightIpTypeLoader(IpRuleFactLoaders owner) : CallerLoader<IpRightIpType>(owner)
    {
        public override ReferenceFactKind<Guid, IpCallerRead<IpRightIpType>> Kind => IpRuleFacts.RightIpType;

        protected override async Task<IpCallerRead<IpRightIpType>?> ReadOneAsync(Guid id, CancellationToken ct)
        {
            var (state, row) = await IpRuleRow.ReadAsync(Owner._read, IpNumbering.RightTable, id, [IpNumbering.IpTypeColumn], ct)
                .ConfigureAwait(false);
            return state switch
            {
                IpRuleRow.ReadState.Missing => null,
                IpRuleRow.ReadState.Read => IpCallerRead<IpRightIpType>.Of(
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
            var (state, row) = await IpRuleRow.ReadAsync(Owner._read, IpLinks.LinkTypeTable, id,
                [IpLinks.LinkTypeCodeColumn, IpLinks.ApplicableTypesColumn], ct).ConfigureAwait(false);
            return state switch
            {
                IpRuleRow.ReadState.Missing => null,
                IpRuleRow.ReadState.Read => IpCallerRead<IpLinkTypeFacts>.Of(new IpLinkTypeFacts(
                    IpFilingTypeReader.TextOf(row!, IpLinks.LinkTypeCodeColumn), IpLinkRules.ParseApplicable(row!))),
                _ => IpCallerRead<IpLinkTypeFacts>.Unreadable,
            };
        }
    }

    private sealed class StageStatusLoader(IpRuleFactLoaders owner) : CallerLoader<IpStageFacts>(owner)
    {
        public override ReferenceFactKind<Guid, IpCallerRead<IpStageFacts>> Kind => IpRuleFacts.StageStatus;

        protected override async Task<IpCallerRead<IpStageFacts>?> ReadOneAsync(Guid id, CancellationToken ct)
        {
            var read = await IpStatusRules.ReadStageAsync(Owner._read, id, ct).ConfigureAwait(false);
            return read.State switch
            {
                IpRuleRow.ReadState.Missing => null,
                IpRuleRow.ReadState.Read => IpCallerRead<IpStageFacts>.Of(IpStatusRules.ToShared(read.Value!)),
                _ => IpCallerRead<IpStageFacts>.Unreadable,
            };
        }
    }

    private sealed class ClosedReasonLoader(IpRuleFactLoaders owner) : CallerLoader<IpClosedReasonFacts>(owner)
    {
        public override ReferenceFactKind<Guid, IpCallerRead<IpClosedReasonFacts>> Kind => IpRuleFacts.ClosedReason;

        protected override async Task<IpCallerRead<IpClosedReasonFacts>?> ReadOneAsync(Guid id, CancellationToken ct)
        {
            var read = await IpStatusRules.ReadClosedReasonAsync(Owner._read, id, ct).ConfigureAwait(false);
            return read.State switch
            {
                IpRuleRow.ReadState.Missing => null,
                IpRuleRow.ReadState.Read => IpCallerRead<IpClosedReasonFacts>.Of(IpStatusRules.ToShared(read.Value!)),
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
            var (state, row) = await IpRuleRow.ReadAsync(Owner._read, IpNumbering.RightTable, id,
                [IpNumbering.IpTypeColumn, IpFilingTypeReader.LookupSelect(IpNumbering.OfficeColumn)], ct).ConfigureAwait(false);
            if (state != IpRuleRow.ReadState.Read)
                return state == IpRuleRow.ReadState.Missing ? null : IpCallerRead<IpRightClassFacts>.Unreadable;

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
