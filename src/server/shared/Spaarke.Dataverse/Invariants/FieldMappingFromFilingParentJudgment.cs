using System.Collections.Concurrent;
using System.Collections.Frozen;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Bulk;
using Spaarke.Dataverse.FieldMapping;

namespace Spaarke.Dataverse.Invariants;

/// <summary>
/// The one judgment of contract row 3 (invariant I-3, the field mapping from the filing parent) on the bulk path, which both
/// <see cref="FieldMappingFromFilingParentDerivation"/> and <see cref="FieldMappingFromFilingParentCheck"/> use
/// (spaarke-data-onboarding-r1 task 015 slice 4d-4). It finds the row's one source, decides whether its values may be copied, and asks
/// the shared <see cref="FilingParentMapping.PlanFill"/> what to fill. Pure: the row, the context and the snapshot only.
/// </summary>
/// <remarks>
/// <para><b>The source</b> is found on the row as the stamp and level derivations left it: the regarding pair, else the single typed
/// parent (<see cref="MappingSourcePrecedence"/>). A stamp that copies the root of the record the row is filed under is no second
/// parent, and neither is a lookup only the Secure decision reads (<see cref="OwnershipLookups.IsSecureOnly"/>).</para>
/// <para><b>Whose values may be copied.</b> The source is one of the parents of an owner answer that says
/// <see cref="OwnerAnswerState.Owned"/> over exactly the row's parents, and <see cref="MappingSourceCopyRule"/> allows it from its own
/// read. That a load can read the record is no evidence.</para>
/// <para><b>Told and not told.</b> A row that gets nothing for a reason that is known is accepted, and the reason is kept. Anything not
/// loaded, not readable, not proven readable or read from different versions is undecided, and the row is refused.</para>
/// <para><b>One bad rule costs one column.</b> A target a load may not fill is left out with its reason before the values are proposed,
/// so no later rule refuses the row for it.</para>
/// <para><b>One version.</b> The source, and the stamps and the level the row takes from it, carry the same row version. What is loaded
/// about the source and the row does not use is not compared.</para>
/// <para><b>Facts are asked before any derivation</b>, about the source of the row as handed in. When a derivation changes which record
/// that is, nothing was loaded for the new one, and the row is undecided.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: Repair's mapping step, whose decisions are the shared members this
/// calls. Extension: its reads and its report are the BFF's, and it asks again later where a load cannot. Cost of doing nothing: a
/// finished import would lack every value a rule copies from the matter or project.</para>
/// </remarks>
internal sealed class FieldMappingFromFilingParentJudgment
{
    /// <summary>The prefix of the assigned people and firms, whatever an environment's list says.</summary>
    private const string AssignedPrefix = "sprk_assigned";

    private const string ServiceRequest = "sprk_servicerequest";

    private const string TypeColumn = RecordColumnSets.RegardingPairTypeColumn;

    private const string IdColumn = RecordColumnSets.RegardingPairIdColumn;

    /// <summary>The secure roots: every core record but the service request, which is none (D-36).</summary>
    internal static readonly FrozenSet<string> SecureRoots = CoreAncestorTaxonomy.CoreRecordEntities
        .Where(table => table != ServiceRequest).ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private readonly string _table;
    private readonly OwnerJudgment _owner;
    private readonly bool _holdsPair;
    private readonly InheritedAccessPermissionJudgment _level;

    /// <summary>The stamp rule of a stamped table; null for a document, which carries no stamp.</summary>
    private readonly CoreAncestorStampJudgment? _stamps;

    /// <summary>What decides the filing of a stamped table; empty for a document.</summary>
    private readonly IReadOnlyList<string> _filing;

    /// <summary>The columns of this table that name a party.</summary>
    private readonly FrozenSet<string> _parties;

    /// <summary>The tables those columns point at. A pair may name one: it owns nothing, files nothing and is no fault.</summary>
    private readonly FrozenSet<string> _partyTables;

    /// <summary>The derivation as the registry knows it, to ask what it may propose. Made when first asked: it holds a judgment too.</summary>
    private readonly Lazy<IRowDerivation> _proposer;

    /// <summary>The registry's answer about each rule target, asked once: it depends on the table and the column only. Rows are judged at
    /// the same time.</summary>
    private readonly ConcurrentDictionary<string, string?> _refusals = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The columns no rule fills on a load, whatever the row. What the registry refuses from this derivation is added per
    /// rule target.</summary>
    private readonly IReadOnlyDictionary<string, string> _neverFilled;

    /// <summary>The judgment for <paramref name="table"/>, a key of <see cref="RecordFilingLookups.ByTable"/>.</summary>
    internal FieldMappingFromFilingParentJudgment(string table)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        _table = table.ToLowerInvariant();
        if (!RecordFilingLookups.ByTable.ContainsKey(_table))
        {
            throw new ArgumentException($"'{table}' is not a table a load maps from a filing parent.", nameof(table));
        }

        _owner = new OwnerJudgment(_table);
        _holdsPair = RecordColumnSets.R1RegardingPairTables.Contains(_table);
        _level = new InheritedAccessPermissionJudgment(_table);
        _stamps = RecordColumnSets.R1CoreAncestorColumns.TryGetValue(_table, out var stamps)
            ? new CoreAncestorStampJudgment(_table, stamps)
            : null;
        _filing = _stamps?.FilingColumns ?? [];
        var parties = CoreAncestorTaxonomy.PartyRegardingColumns.GetValueOrDefault(_table) ?? [];
        _parties = parties.Select(p => p.Column).ToFrozenSet(StringComparer.OrdinalIgnoreCase);
        _partyTables = parties.Select(p => p.Target).ToFrozenSet(StringComparer.OrdinalIgnoreCase);

        var never = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var column in LandingColumns.WriterOwned)
        {
            never.TryAdd(column, LoadedMappingReason.LandingColumn);
        }

        foreach (var column in _filing.Where(column => !_parties.Contains(column)))
        {
            never.TryAdd(column, LoadedMappingReason.DecidesFiling);
        }

        _neverFilled = never;
        _proposer = new Lazy<IRowDerivation>(() => new FieldMappingFromFilingParentDerivation(_table));
    }

    /// <summary>The facts <see cref="Judge"/> reads for <paramref name="row"/>, as handed in.</summary>
    internal IReadOnlyList<ReferenceFactRequest> FactsNeeded(InvariantRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (Read(row, out _) is not { } filed)
        {
            return [];
        }

        var requests = new List<ReferenceFactRequest>(_owner.AnswerNeeded(row));
        if (filed.AskedType is { } typeId)
        {
            if (filed.Pair.Shape == RegardingPairShape.Whole)
            {
                requests.Add(RegardingRecordUrlCheck.RecordTypeTable.For(typeId));
                requests.Add(MappingPlan.Fact.For(PlanKey(filed, null)));
                requests.Add(MappingParent.Fact.For(SourceKey(filed, null)));
            }
        }
        else if (SourceOf(filed, null).Source is { } source)
        {
            requests.Add(MappingPlan.Fact.For(PlanKey(filed, source)));
            requests.Add(MappingParent.Fact.For(SourceKey(filed, source)));
        }

        return requests;
    }

    /// <summary>What <paramref name="row"/> gets from its filing parent.</summary>
    internal FilingParentFill Judge(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(refs);
        if (Read(row, out var unread) is not { } filed)
        {
            return unread!;
        }

        if (FindSource(row, filed, refs, out var source) is { } settled)
        {
            return settled;
        }

        if (FindRules(row, filed, source, refs, out var plan) is { } decided)
        {
            return decided;
        }

        if (OwnerOf(row, source, refs, out var rowOwner) is { } unowned)
        {
            return unowned;
        }

        return ReadSource(row, filed, source, plan, refs, out var read) is { } unusable
            ? unusable
            : Apply(row, context, refs, filed, source, plan, read, rowOwner);
    }

    // ── Finding the source ────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The merged row with its parents and pair; null with the refusal when what it is filed under was not read.</summary>
    private Filed? Read(InvariantRow row, out FilingParentFill? unread)
    {
        unread = null;
        if (_owner.ReadParents(row, out var held) is { IsAccepted: false } fault)
        {
            unread = Undecided(fault.Column, "the records it is filed under could not be told");
            return null;
        }

        var merged = Merge(row);
        var pair = default(RegardingPair);
        if (_holdsPair)
        {
            if (!InheritedAccessPermissionJudgment.TryMerge(row, TypeColumn, out var type))
            {
                unread = Undecided(TypeColumn, $"the stored value of '{TypeColumn}' was not read");
                return null;
            }

            if (!InheritedAccessPermissionJudgment.TryMerge(row, IdColumn, out var id))
            {
                unread = Undecided(IdColumn, $"the stored value of '{IdColumn}' was not read");
                return null;
            }

            if (!RegardingPair.TryIdText(id, out var text))
            {
                unread = Undecided(IdColumn, $"'{IdColumn}' is not text");
                return null;
            }

            if (merged.Contains(IdColumn))
            {
                merged[IdColumn] = text;
            }

            pair = RegardingPair.Of(type, id);
        }

        // A row filed under an intermediate is mapped from that record. Every core-ancestor lookup is dropped from its parents, whoever set
        // it: the stamp derivation, the stored row, or the load itself on a row that also names the core record. Whether such a lookup is
        // right is the stamp rule's question (row 4), which judges the roots the intermediate can carry and no other
        // (CoreAncestorTaxonomy.CarriableRootTypes). Here it only never counts as a second parent.
        var copies = CoreAncestorTaxonomy.ClassifyStampSource(_table, merged, _parties).Kind == StampSourceKind.Source
            ? CoreAncestorTaxonomy.CoreAncestorLookups.Select(l => l.LookupAttribute).ToHashSet(StringComparer.OrdinalIgnoreCase)
            : [];
        var parents = held
            .Where(p => !OwnershipLookups.IsSecureOnly(_table, p.Column) && !copies.Contains(p.Column))
            .Select(p => new MappingSourceRecord(p.Table, p.Id))
            .Distinct()
            .ToList();
        return new Filed(merged, parents, pair, MappingSourcePrecedence.RecordTypeToRead(null, null, merged.Attributes));
    }

    /// <summary>The merged row: the supplied payload over what the stored row holds. It names no table, because it is never written.</summary>
    private static Entity Merge(InvariantRow row)
    {
        var merged = new Entity();
        foreach (var (column, value) in (row.Operation.StoredRow?.Attributes ?? []).Concat(row.Row.Attributes))
        {
            if (RowSupply.IsSupplied(value))
            {
                merged[column] = value;
            }
        }

        return merged;
    }

    private static MappingSourceAnswer SourceOf(Filed filed, RecordTypeAnswer? type) =>
        MappingSourcePrecedence.Decide(null, null, filed.Row.Attributes, filed.Parents, type);

    /// <summary>The row's one source; or the outcome when there is none to map from.</summary>
    private FilingParentFill? FindSource(InvariantRow row, Filed filed, IReferenceSnapshot refs, out MappingSourceRecord source)
    {
        source = default;
        RecordTypeAnswer? type = null;
        if (filed.AskedType is { } typeId)
        {
            // Row NEW-7 judges a pair that is not whole. A type nobody named a table for could not be told.
            type = filed.Pair.Shape == RegardingPairShape.Whole
                   && refs.Lookup(RegardingRecordUrlCheck.RecordTypeTable, typeId).TryGetValue(out var named)
                   && !string.IsNullOrWhiteSpace(named)
                ? new RecordTypeAnswer(named, false)
                : RecordTypeAnswer.Fault;
        }

        var answer = SourceOf(filed, type);
        switch (answer.Kind)
        {
            case MappingSourceAnswerKind.None:
                return ThreadOf(row) ?? FilingParentFill.Nothing(LoadedMappingReason.NoParent);
            case MappingSourceAnswerKind.Unclear:
                return FilingParentFill.Nothing(LoadedMappingReason.SourceUnclear);
            case MappingSourceAnswerKind.RegardingPair or MappingSourceAnswerKind.TypedParent when answer.Source is { } found:
                source = found;
                break;
            default:
                return Undecided(TypeColumn, $"the table its regarding type ('{TypeColumn}') names is not known");
        }

        if (_partyTables.Contains(source.Table))
        {
            return FilingParentFill.Nothing(LoadedMappingReason.PairNamesAParty, source);
        }

        var table = source.Table;
        return _owner.Lookups.Any(l => l.Target == table && !OwnershipLookups.IsSecureOnly(_table, l.Column))
            ? null
            : FilingParentFill.Refused(FilingParentFillState.NotAFilingSource, TypeColumn,
                $"The regarding type ('{TypeColumn}') of this {_table} names a kind of record a {_table} is not filed under, so nothing says "
                + "which record its values come from. It is not written; name the record it is filed under.", source);
    }

    /// <summary>The outcome of a message nothing but a thread files, or whose thread was not read; null when it is in no thread. A load
    /// cannot ask what a thread gives, so this is not told, which is not the same as filed under nothing. The owner rules refuse such a row
    /// first (<see cref="OwnerCheck.UndecidedCode"/>).</summary>
    private FilingParentFill? ThreadOf(InvariantRow row)
    {
        if (_owner.ThreadColumn is not { } column)
        {
            return null;
        }

        var isRead = InheritedAccessPermissionJudgment.TryMerge(row, column, out var thread);
        return isRead && thread is null
            ? null
            : Undecided(column, isRead ? $"it belongs to a thread ('{column}')" : $"the stored value of '{column}' was not read");
    }

    /// <summary>The rules from the source's table; or the outcome when there are none, or they could not be told.</summary>
    private FilingParentFill? FindRules(
        InvariantRow row, Filed filed, MappingSourceRecord source, IReferenceSnapshot refs, out MappingPlan plan)
    {
        if (!refs.Lookup(MappingPlan.Fact, PlanKey(filed, source)).TryGetValue(out plan) || plan.State == MappingPlanState.Undetermined)
        {
            return Undecided(null, $"the field-mapping rules from {source.Table} were not loaded", source);
        }

        if (plan.State == MappingPlanState.SeveralProfiles)
        {
            return Undecided(null, $"more than one active field-mapping profile maps from {source.Table}; leave one active", source);
        }

        if (plan.State == MappingPlanState.NoProfile || plan.Rules.IsEmpty)
        {
            return FilingParentFill.Nothing(LoadedMappingReason.NoRules, source);
        }

        if (!string.Equals(plan.SourceTable, source.Table, StringComparison.OrdinalIgnoreCase))
        {
            return Undecided(null, $"the field-mapping rules that were loaded are not those from {source.Table}", source);
        }

        if (plan.TargetColumns.Count == 0 || !DescribesItsAccess(plan))
        {
            return Undecided(null, $"the columns of {source.Table} or of {_table} were not loaded", source);
        }

        return row.Operation.Kind == InvariantOperationKind.Update && plan.ConferringColumns is null
            ? Undecided(null, $"which columns of a {_table} give access was not loaded", source)
            : null;
    }

    /// <summary>Whether the source's metadata holds the columns that decide who sees a record of its table: the Secure flag of a secure
    /// root, and the Access Permission of a table that has one. Nothing is mapped from a source without them.</summary>
    private static bool DescribesItsAccess(MappingPlan plan) =>
        plan.SourceColumns.Count > 0
        && (!SecureRoots.Contains(plan.SourceTable!) || plan.SourceColumns.ContainsKey(RecordColumnSets.SecureFlagColumn))
        && ((!SecureRoots.Contains(plan.SourceTable!) && !RecordFilingLookups.ByTable.ContainsKey(plan.SourceTable!))
            || plan.SourceColumns.ContainsKey(RecordColumnSets.AccessPermissionColumn));

    // ── Whose values may be copied ────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Who the row will belong to, once the owner answer covers the source: the answered team for a new row, its stored owner for a
    /// stored one; or the refusal.</summary>
    private FilingParentFill? OwnerOf(
        InvariantRow row, MappingSourceRecord source, IReferenceSnapshot refs, out EntityReference? owner)
    {
        owner = null;
        if (!_owner.Ask(row, out var question).IsAccepted
            || question is null
            || !_owner.Use(row, question, refs, out var answer).IsAccepted
            || answer.State != OwnerAnswerState.Owned
            || !answer.Parents.Contains((source.Table, source.RecordId)))
        {
            return Undecided(OwnerJudgment.OwnerColumn, "Spaarke has not answered that it belongs with the record its values come from", source);
        }

        if (row.Operation.Kind == InvariantOperationKind.Create)
        {
            owner = new EntityReference("team", answer.TeamId);
            return null;
        }

        owner = row.Operation.ReadStored(OwnerJudgment.OwnerColumn).Value as EntityReference;
        return owner is null ? Undecided(OwnerJudgment.OwnerColumn, "its stored owner was not read", source) : null;
    }

    /// <summary>The source as read, every column the rules need of it proven readable and from one version; or the refusal.</summary>
    private FilingParentFill? ReadSource(
        InvariantRow row, Filed filed, MappingSourceRecord source, MappingPlan plan, IReferenceSnapshot refs, out MappingParent read)
    {
        read = MappingParent.Undetermined;
        if (ColumnsToRead(plan, out var unknown) is not { } needed)
        {
            return Undecided(null, $"whether the column '{unknown}' of {source.Table} is field-secured is not known", source);
        }

        if (!refs.Lookup(MappingParent.Fact, SourceKey(filed, source)).TryGetValue(out var found)
            || found.State != MappingParentState.Found
            || found.Row.Id != source.RecordId
            || !string.Equals(found.Row.LogicalName, source.Table, StringComparison.OrdinalIgnoreCase))
        {
            return Undecided(null, $"the {source.Table} it is filed under was not loaded", source);
        }

        if (!IsOneRead(row, source, found.RowVersion, refs))
        {
            return Undecided(null, $"the {source.Table} it is filed under was not read from one version of that record", source);
        }

        if (needed.FirstOrDefault(column => !found.IsReadable(column)) is { } unproven)
        {
            return Undecided(null, $"the column '{unproven}' of the {source.Table} it is filed under is not proven readable", source);
        }

        read = found;
        return null;
    }

    /// <summary>
    /// The columns of the source that have to be read and proven readable before anything of it is copied: those a rule that can fill
    /// something reads (<see cref="FilingParentMapping.PlanSource"/>), and those that decide whether it may be copied. The parent's loader
    /// asks for exactly these, so the two never differ. Null when the metadata does not say whether <paramref name="unknown"/>, a column any
    /// rule reads, is field-secured: then nothing is mapped, whichever rule it is.
    /// </summary>
    internal IReadOnlyList<string>? ColumnsToRead(MappingPlan plan, out string? unknown)
    {
        unknown = FilingParentMapping.PlanSource(plan.SourceTable!, plan.Rules, plan.SourceColumns).UnknownColumn;
        if (unknown is not null)
        {
            return null;
        }

        var copied = FilingParentMapping.PlanSource(plan.SourceTable!, [.. plan.Rules.Where(rule => CanFill(rule, plan))], plan.SourceColumns).Copyable ?? [];
        return
        [
            .. copied
                .Concat(MappingSourceCopyRule.SourceColumns(SecureRoots.Contains(plan.SourceTable!)))
                .Concat(plan.SourceColumns.ContainsKey(RecordColumnSets.AccessPermissionColumn) ? [RecordColumnSets.AccessPermissionColumn] : [])
                .Distinct(StringComparer.OrdinalIgnoreCase),
        ];
    }

    /// <summary>Whether the rule fills its column on some row of this table. What it reads is not needed when it never does.</summary>
    private bool CanFill(FieldMappingRuleEntity rule, MappingPlan plan) =>
        !string.IsNullOrEmpty(rule.TargetField)
        && !(rule.TargetFieldType == CreateTimeFieldMapping.FieldTypeLookup
             && rule.MappingType is CreateTimeFieldMapping.MappingTypeConcat or CreateTimeFieldMapping.MappingTypeTemplate)
        && !MappingFloor.Holds(_table, rule.TargetField)
        && NeverFilledOnAnyRow(rule.TargetField, plan) is null;

    /// <summary>The tables a rule can copy from: those <see cref="FindSource"/> takes a source of, in ordinal order.</summary>
    internal IReadOnlyList<string> SourceTables =>
    [
        .. _owner.Lookups.Where(l => !OwnershipLookups.IsSecureOnly(_table, l.Column) && !_partyTables.Contains(l.Target))
            .Select(l => l.Target).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal),
    ];

    /// <summary>Why no rule fills <paramref name="target"/> on any row, the fixed floor and the columns that file a row included, in the order a
    /// row is judged; null when one may.</summary>
    internal string? WhyNeverFilled(string target, MappingPlan plan) =>
        MappingFloor.Refusal(_table, target) ?? NeverFilledOnAnyRow(target, plan) ?? MappingFloor.ProtectedReason(_table, target)
        ?? (FilingParentMapping.IsFilingColumn(_table, target) ? FieldMappingReason.ValueWouldRefile : null);

    /// <summary>Why a load never fills <paramref name="target"/>, whatever the row; null when it may. Beside the fixed floor, which has its
    /// own reasons (<see cref="MappingFloor"/>).</summary>
    private string? NeverFilledOnAnyRow(string target, MappingPlan plan)
    {
        if (_neverFilled.TryGetValue(target, out var reason))
        {
            return reason;
        }

        // The message columns of a communication are the message itself: they come from the source's own row, and no rule fills them.
        if (_table == RecordColumnSets.MessageTable && RecordColumnSets.MessageColumns.Contains(target))
        {
            return LoadedMappingReason.SetBySpaarke;
        }

        // The registry's own judgment of a derived column, so a rule onto one it refuses costs that column and not the row.
        if (_refusals.GetOrAdd(target, column => RecordInvariantRegistry.RefusalOfProposing(_proposer.Value, _table, column)) is { } refused)
        {
            return refused == ColumnSupplyCheck.NotFromDerivationCode
                ? LoadedMappingReason.SuppliedElsewhere
                : LoadedMappingReason.SetBySpaarke;
        }

        return !MappingFloor.Holds(_table, target)
               && (!plan.TargetColumns.TryGetValue(target, out var column) || column is { IsValidForCreate: false, IsValidForUpdate: false })
            ? FieldMappingReason.ColumnNotWritable
            : null;
    }

    /// <summary>Whether the level and the stamps the row takes from the source, as their own rules find them, come from
    /// <paramref name="version"/> of it. One that states no version does not.</summary>
    /// <remarks>The stamps are a second barrier. Every table a stamp is copied from is a filing parent of the row, so the level rule
    /// compares the two first and refuses the row (<see cref="InheritedAccessPermissionCheck.UndecidedCode"/>). It is kept for
    /// <see cref="FieldMappingFromFilingParentDerivation.PlanFor"/>, which runs without that rule.</remarks>
    private bool IsOneRead(InvariantRow row, MappingSourceRecord source, string? version, IReferenceSnapshot refs)
    {
        if (string.IsNullOrWhiteSpace(version))
        {
            return false;
        }

        bool Same(bool isLoaded, string? other) => !isLoaded || string.Equals(version, other, StringComparison.Ordinal);

        var level = _level.AnswerFrom(row, source.Table, source.RecordId, refs);
        var stamps = _stamps?.AnswerFrom(row, source.Table, source.RecordId, refs) ?? FactLookup<CoreAncestorRowDerivation>.NotLoaded;
        return Same(level.IsLoaded, level.TryGetValue(out var given) ? given.RowVersion : null)
               && Same(stamps.IsLoaded, stamps.TryGetValue(out var root) ? root.RowVersion : null);
    }

    // ── Applying the rules ────────────────────────────────────────────────────────────────────────────────────────────

    private FilingParentFill Apply(
        InvariantRow row,
        InvariantWriteContext context,
        IReferenceSnapshot refs,
        Filed filed,
        MappingSourceRecord source,
        MappingPlan plan,
        MappingParent read,
        EntityReference? rowOwner)
    {
        var copy = MappingSourceCopyRule.Decide(SecureRoots.Contains(source.Table), read.Row, rowOwner, read.SecureOwnerTeam);
        if (copy.Verdict == MappingSourceCopyVerdict.Unknown)
        {
            return Undecided(OwnerJudgment.OwnerColumn, $"whether the {source.Table} it is filed under is Secure is not known", source);
        }

        if (copy.Verdict == MappingSourceCopyVerdict.Secure)
        {
            return FilingParentFill.Refused(FilingParentFillState.SourceSecure, OwnerJudgment.OwnerColumn,
                $"The {source.Table} this {_table} is filed under is Secure, and Spaarke answered that the row is not. Nothing is copied from "
                + "it and the row is not written; load the row again when both agree.", source);
        }

        var access = MappingSourceAccessRule.AccessOf(plan.SourceColumns.ContainsKey(RecordColumnSets.AccessPermissionColumn), read.Row);
        var levelIsKnown = InheritedAccessPermissionJudgment.TryMerge(row, RecordColumnSets.AccessPermissionColumn, out var level);
        var isRestricted = level is OptionSetValue { Value: AccessPermissionLevels.Restricted };
        var mayCopy = MappingSourceAccessRule.MayCopyInto(access, isRestricted);
        if (!mayCopy && access == MappingSourceAccess.Unreadable)
        {
            return Undecided(RecordColumnSets.AccessPermissionColumn,
                $"the Access Permission of the {source.Table} it is filed under is no known level", source);
        }

        if (!mayCopy && !levelIsKnown)
        {
            return Undecided(RecordColumnSets.AccessPermissionColumn,
                $"the stored value of '{RecordColumnSets.AccessPermissionColumn}' was not read", source);
        }

        var isNew = row.Operation.Kind == InvariantOperationKind.Create;
        var operation = isNew ? MappedValueOperation.Create : MappedValueOperation.Update;
        var refill = isNew ? null : SameBatchRefill.Of(row, context, refs);
        var never = ColumnsALoadNeverFills(row, plan, refill);
        var result = FilingParentMapping.PlanFill(
            new FilingParentMappingInput
            {
                Table = _table,
                Row = filed.Row,
                SourceTable = source.Table,
                Source = read.Row,
                Rules = plan.Rules,
                SourceColumns = plan.SourceColumns,
                TargetColumns = plan.TargetColumns,
                Operation = operation,
                AlsoNeverFill = never,
                Conferring = isNew ? ConferringColumns.NoneOnCreate
                    : refill is null ? ConferringColumns.Added : ConferringColumns.AddedUnlessRefilled(refill),
                AlsoRefused = FrozenDictionary<string, string>.Empty,
                AlsoFilingColumns = FrozenSet<string>.Empty,
                IsEmailDocument = false, // the row's own columns say so; every record link is another writer's here
                CopyDecision = copy,
                SourceAccess = access,
                RowIsRestricted = isRestricted,
            },
            [], NullLogger.Instance);

        if (!mayCopy)
        {
            return FilingParentFill.Nothing(FieldMappingReason.SourceRestricted, source, result.Targets);
        }

        var fill = result.FaultedTargets.Count > 0
            ? Undecided(result.FaultedTargets.Order(StringComparer.Ordinal).First(), "a field-mapping rule failed", source)
            : WithoutWhatChangesTheRow(row, filed, source, plan, result, target => NotTold(target, source.Table, plan, read, operation, result.Misfits));
        return fill with { RuleWarnings = result.RuleWarnings };
    }

    /// <summary>The rule targets a load leaves alone on this row, each with its reason. What the source supplies is first, read from the
    /// row as handed in, so both readings of the row agree. On an Update the access-conferring columns, Spaarke's and the environment's,
    /// and every assigned column are among them, except an empty one <paramref name="refill"/> allows. Spaarke's own are named whether or
    /// not a rule targets them, because the shared member asks for them (<see cref="ConferringColumns.MissingFrom"/>).</summary>
    private Dictionary<string, string> ColumnsALoadNeverFills(InvariantRow row, MappingPlan plan, SameBatchRefill? refill)
    {
        var never = new Dictionary<string, string>(_neverFilled, StringComparer.OrdinalIgnoreCase);
        var isUpdate = row.Operation.Kind == InvariantOperationKind.Update;
        var handed = OwnerJudgment.AsHandedIn(row);
        foreach (var target in plan.Rules.Select(r => r.TargetField).Where(t => !string.IsNullOrEmpty(t)))
        {
            // A value the shared rules read as none, a reference by alternate key, is still the source's.
            if (InheritedAccessPermissionJudgment.Supplies(handed, target) || handed.SuppliedColumns?.Contains(target) == true)
            {
                never[target] = LoadedMappingReason.SuppliedBySource;
                continue;
            }

            if (NeverFilledOnAnyRow(target, plan) is { } reason)
            {
                never.TryAdd(target, reason);
            }

            if (!isUpdate)
            {
                continue;
            }

            if (row.Operation.ReadStored(target).State == StoredValueState.Unread)
            {
                never.TryAdd(target, LoadedMappingReason.StoredValueNotRead);
            }

            var confers = plan.ConferringColumns!.Contains(target) || target.StartsWith(AssignedPrefix, StringComparison.OrdinalIgnoreCase);
            if (confers && refill?.Allows(target) != true)
            {
                never.TryAdd(target, LoadedMappingReason.AssignedOnUpdate);
            }

            // A party on an Update that names no filing would have the stamp rules judge a filing the load did not touch.
            if (_parties.Contains(target)
                && !_filing.Any(column => InheritedAccessPermissionJudgment.Supplies(handed, column)))
            {
                never.TryAdd(target, LoadedMappingReason.DecidesFiling);
            }
        }

        if (isUpdate && RecordColumnSets.AccessConferringColumns.TryGetValue(_table, out var conferring))
        {
            foreach (var (column, _) in conferring.Where(c => refill?.Allows(c.Column) != true))
            {
                never.TryAdd(column, LoadedMappingReason.AssignedOnUpdate);
            }
        }

        return never;
    }

    /// <summary>Why it could not be told whether <paramref name="target"/> is filled, or with what; null when it was told. A target that is
    /// left out whatever the missing part says was told. With it, the source column whose label or name was not there, when that is why.</summary>
    private (string Why, string? WithoutText)? NotTold(
        MappedTargetOutcome target,
        string sourceTable,
        MappingPlan plan,
        MappingParent read,
        MappedValueOperation operation,
        IReadOnlyDictionary<string, object> misfits)
    {
        if (misfits.TryGetValue(target.Column, out var value)
            && plan.TargetColumns.TryGetValue(target.Column, out var metadata)
            && PartNotStated(metadata, value, operation) is { } part)
        {
            return ($"the column '{target.Column}' was loaded without {part}", null);
        }

        // Another text may fit where this one does not; no text makes a column writable or changes its type. The floor answers "no value"
        // too, for a column no rule fills.
        var dependsOnTheText = target.State == MappedTargetState.Filled || target.Reason switch
        {
            FieldMappingReason.NoValue => !MappingFloor.Holds(_table, target.Column),
            FieldMappingReason.ValueTooLong or FieldMappingReason.ValueOutOfRange or FieldMappingReason.OptionNotAccepted => true,
            _ => false,
        };
        return dependsOnTheText && ColumnWithoutItsText(target.Column, sourceTable, plan, read) is { } unnamed
            ? ($"the label or name of the column '{unnamed}', which a rule writes as text, was not loaded", unnamed)
            : null;
    }

    /// <summary>The part of <paramref name="column"/>'s metadata that is not stated and is the only reason <paramref name="value"/> does not
    /// fit it: with that part in the value's favor, <see cref="MappedValueFit"/> takes the value. Null when there is none.</summary>
    private static string? PartNotStated(ColumnMetadata column, object value, MappedValueOperation operation)
    {
        var maySet = operation == MappedValueOperation.Create ? column.IsValidForCreate : column.IsValidForUpdate;
        if (column.AttributeType is null)
        {
            return maySet == false ? null : "its type";
        }

        IReadOnlyList<int>? options = value switch
        {
            OptionSetValue option => [option.Value],
            OptionSetValueCollection several => [.. several.Where(o => o is not null).Select(o => o.Value)],
            _ => null,
        };
        var completed = column with
        {
            IsValidForCreate = column.IsValidForCreate ?? true,
            IsValidForUpdate = column.IsValidForUpdate ?? true,
            MinValue = column.MinValue ?? decimal.MinValue,
            MaxValue = column.MaxValue ?? decimal.MaxValue,
            Targets = column.Targets is not { Count: > 0 } && value is EntityReference named ? [named.LogicalName] : column.Targets,
            OptionValues = column.OptionValues ?? options,
        };
        var (refusal, _) = MappedValueFit.Check(
            new Dictionary<string, ColumnMetadata>(StringComparer.OrdinalIgnoreCase) { [column.LogicalName] = completed },
            column.LogicalName, value, operation);
        return refusal is not null ? null
            : maySet is null ? "whether a load may set it"
            : value is EntityReference ? "its tables"
            : options is not null ? "its options"
            : "its range";
    }

    /// <summary>The source column that a rule onto <paramref name="target"/> writes as text and whose text was not read: a choice without
    /// its label, or a lookup without its name. Null when there is none. Any applied rule onto the target counts, also one a later rule
    /// overwrites.</summary>
    private static string? ColumnWithoutItsText(string target, string sourceTable, MappingPlan plan, MappingParent read)
    {
        var planned = FilingParentMapping.PlanSource(sourceTable, plan.Rules, plan.SourceColumns);
        var copied = planned.Copyable ?? [];
        return planned.AppliedRules
            .Where(rule => string.Equals(rule.TargetField, target, StringComparison.OrdinalIgnoreCase) && WritesText(rule))
            .SelectMany(rule => CreateTimeFieldMapping.CollectSourceColumns([rule]))
            .Where(column => copied.Contains(column, StringComparer.OrdinalIgnoreCase))
            .FirstOrDefault(column => read.Row.Attributes.TryGetValue(column, out var value) && value switch
            {
                OptionSetValue or OptionSetValueCollection =>
                    !read.Row.FormattedValues.TryGetValue(column, out var label) || string.IsNullOrWhiteSpace(label),
                EntityReference reference => string.IsNullOrWhiteSpace(reference.Name),
                _ => false,
            });
    }

    /// <summary>Whether the rule makes a text of what it reads: every expression, and a copy into a text column.</summary>
    private static bool WritesText(FieldMappingRuleEntity rule) => rule.MappingType switch
    {
        CreateTimeFieldMapping.MappingTypeConcat or CreateTimeFieldMapping.MappingTypeTemplate => true,
        CreateTimeFieldMapping.MappingTypeCopy =>
            rule.TargetFieldType is CreateTimeFieldMapping.FieldTypeText or CreateTimeFieldMapping.FieldTypeMemo,
        _ => false,
    };

    /// <summary>The outcomes with their own reason where nothing was filled because the rule reads an access-model column, which the shared
    /// member answers with "no value".</summary>
    private static List<MappedTargetOutcome> NamingAccessModelRules(List<MappedTargetOutcome> targets, MappingPlan plan)
    {
        var reading = FilingParentMapping.PlanSource(plan.SourceTable!, plan.Rules, plan.SourceColumns).AccessModelTargets;
        return reading.Count == 0
            ? targets
            : [.. targets.Select(t => t.Reason == FieldMappingReason.NoValue && reading.Contains(t.Column, StringComparer.OrdinalIgnoreCase)
                ? t with { Reason = LoadedMappingReason.ReadsAccessModelColumn }
                : t)];
    }

    /// <summary>The result less two values that would change what the row is: an email's mark on an ordinary document, and a party
    /// that is the record the regarding pair names, which the stamp rule would read as a row filed under nothing. Undecided when
    /// <paramref name="notTold"/> says so of another target.</summary>
    private FilingParentFill WithoutWhatChangesTheRow(
        InvariantRow row, Filed filed, MappingSourceRecord source, MappingPlan plan, FilingParentMappingResult result,
        Func<MappedTargetOutcome, (string Why, string? WithoutText)?> notTold)
    {
        var isEmail = _table != RecordColumnSets.DocumentTable || EmailDocumentLinkCheck.NamesItsCommunication(row.Operation);
        var hasPair = RegardingPair.TryReadId(filed.Row.Attributes.TryGetValue(IdColumn, out var id) ? id : null, out var paired);

        string? Changes(string column, object value) =>
            !isEmail && EmailDocumentLinkCheck.IsMark(column, value) ? LoadedMappingReason.EmailMark
            : hasPair && _parties.Contains(column) && value is EntityReference party && party.Id == paired ? LoadedMappingReason.DecidesFiling
            : null;

        var fill = new Dictionary<string, object>(StringComparer.Ordinal);
        var targets = new List<MappedTargetOutcome>(result.Targets.Count);
        foreach (var target in result.Targets)
        {
            var made = result.Fill.TryGetValue(target.Column, out var fits) ? fits : result.Misfits.GetValueOrDefault(target.Column);
            if (made is not null && Changes(target.Column, made) is { } reason)
            {
                targets.Add(target.State == MappedTargetState.Filled
                    ? new MappedTargetOutcome(target.Column, MappedTargetState.LeftOut, reason)
                    : target);
                continue;
            }

            if (notTold(target) is { } untold)
            {
                return Undecided(target.Column, untold.Why, source) with { SourceColumnWithoutText = untold.WithoutText };
            }

            targets.Add(target);
            if (target.State == MappedTargetState.Filled)
            {
                fill[target.Column] = result.Fill[target.Column];
            }
        }

        return new FilingParentFill(FilingParentFillState.Applied, null, null, null, source, fill, NamingAccessModelRules(targets, plan),
            [.. result.SecuredCopies.Where(copy => fill.ContainsKey(copy.TargetColumn))]);
    }

    private MappingPlanKey PlanKey(Filed filed, MappingSourceRecord? source) =>
        filed.AskedType is { } typeId
            ? MappingPlanKey.OfRecordType(_table, typeId)
            : MappingPlanKey.OfTable(_table, source!.Value.Table);

    private MappingParentKey SourceKey(Filed filed, MappingSourceRecord? source) =>
        filed.AskedType is { } typeId
            ? MappingParentKey.OfPair(_table, typeId, filed.Pair.RecordId)
            : MappingParentKey.OfRecord(_table, source!.Value.Table, source.Value.RecordId);

    private FilingParentFill Undecided(string? column, string why, MappingSourceRecord? source = null) =>
        FilingParentFill.Refused(FilingParentFillState.Undecided, column,
            $"Spaarke could not tell what this {_table} gets from the record it is filed under: {why}. It is not written; load the row again "
            + "when it can be told.", source);

    /// <summary>What the row is filed under. <see cref="AskedType"/> is the record type whose table the pair needs, or null.</summary>
    private sealed record Filed(Entity Row, IReadOnlyList<MappingSourceRecord> Parents, RegardingPair Pair, Guid? AskedType);
}
