using Microsoft.Xrm.Sdk;

namespace Spaarke.Dataverse.Invariants;

/// <summary>
/// The one judgment of contract row 7 (invariant I-16, the inherited Access Permission) on the bulk path, which both
/// <see cref="InheritedAccessPermissionDerivation"/> and <see cref="InheritedAccessPermissionCheck"/> use (spaarke-data-onboarding-r1
/// task 015 slice 4d-3): the level the records a row is filed under give it, and the access record that says so. Pure: the row and
/// the snapshot only.
/// </summary>
/// <remarks>
/// <para><b>Parents.</b> Every filing lookup of the table (<see cref="RecordFilingLookups"/>) the row will hold: the payload's value
/// when supplied, else the stored one. The level is the most restrictive over ALL of them, so a project beside the matter counts.
/// A lookup the stamp derivation filled counts exactly as a supplied one.</para>
/// <para><b>Facts are asked before any derivation</b>, so a filled lookup has no fact under its own table and id. It is found
/// (1) under the regarding pair it was filled from (<see cref="InheritedPermissionKey.OfPair"/>), or (2) through the record it was
/// copied from: an intermediate's core record is one of that intermediate's own filing parents, and a core record is always a top,
/// so what the intermediate gives already holds what its core record gives. Any other filled lookup is undecided.</para>
/// <para><b>Nothing to give.</b> A row with no filing parent, or filed only under threads with no regarding record (#3707), gets no
/// level and no access record.</para>
/// <para><b>Create.</b> The level is derived, Standard included, and on a table whose rows record their own narrowing
/// (<see cref="RecordColumnSets.NarrowingRecordTables"/>) the plain inherited record with it
/// (<see cref="AccessInheritanceText.PlainInherited"/>).</para>
/// <para><b>Update.</b> Judged only when the payload can move the filing. A load never overwrites a stored value: an empty level is
/// filled; a stored level below what the parents give is refused; one at or above it stays, because it may be the row's own
/// narrowing, and the reconcile job settles it. A stored access record always stays; an empty one is filled only beside the level
/// the parents give.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: the BFF's <c>InheritedAccessPermission.ResolveAsync</c> and
/// <c>DecideDocument</c>. Extension: they read Dataverse and live where the job cannot reference them; the ranking, the filing map
/// and the record's text are shared with them. Cost of doing nothing: a record filed under a Restricted matter would load as
/// Standard.</para>
/// </remarks>
internal sealed class InheritedAccessPermissionJudgment
{
    private const string LevelColumn = RecordColumnSets.AccessPermissionColumn;

    private const string RecordColumn = RecordColumnSets.DocumentAccessRecordColumn;

    private const string TypeColumn = RecordColumnSets.RegardingPairTypeColumn;

    private const string IdColumn = RecordColumnSets.RegardingPairIdColumn;

    private readonly string _table;
    private readonly IReadOnlyList<(string Column, string Target)> _filing;
    private readonly bool _holdsPair;
    private readonly bool _recordsOwnNarrowing;

    /// <summary>Every column whose value can move the filing: the lookups, the pair, and what the stamp derivation reads.</summary>
    private readonly IReadOnlyList<string> _moves;

    /// <summary>The judgment for <paramref name="table"/>, a key of <see cref="RecordFilingLookups.ByTable"/>.</summary>
    internal InheritedAccessPermissionJudgment(string table)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        _table = table.ToLowerInvariant();
        if (!RecordFilingLookups.ByTable.TryGetValue(_table, out var filing))
        {
            throw new ArgumentException($"'{table}' is not a table whose Access Permission a load derives.", nameof(table));
        }

        _filing = filing;
        _holdsPair = RecordColumnSets.R1RegardingPairTables.Contains(_table);
        _recordsOwnNarrowing = RecordColumnSets.NarrowingRecordTables.Contains(_table);
        _moves =
        [
            .. _filing.Select(l => l.Column),
            .. _holdsPair ? [TypeColumn, IdColumn] : Array.Empty<string>(),
            .. RecordColumnSets.R1CoreAncestorColumns.TryGetValue(_table, out var stamps)
                ? new CoreAncestorStampJudgment(_table, stamps).FilingColumns
                : [],
        ];
    }

    /// <summary>The columns this rule derives on the table.</summary>
    internal IReadOnlyList<string> DerivedColumns => _recordsOwnNarrowing ? [LevelColumn, RecordColumn] : [LevelColumn];

    /// <summary>The facts <see cref="Judge"/> reads for <paramref name="row"/>, as handed in.</summary>
    internal IReadOnlyList<ReferenceFactRequest> FactsNeeded(InvariantRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (Read(row, out _) is not { } filed)
        {
            return [];
        }

        var requests = filed.Parents.Select(p => InheritedPermission.Fact.For(KeyOf(p))).ToList();
        if (filed.Pair.Shape == RegardingPairShape.Whole && filed.Parents.All(p => p.Id != filed.Pair.RecordId))
        {
            requests.Add(InheritedPermission.Fact.For(KeyOf(filed.Pair)));
        }

        return requests;
    }

    /// <summary>The judgment of <paramref name="row"/>: a refusal, or accepted with the values to fill.</summary>
    internal InheritedOutcome Judge(InvariantRow row, IReferenceSnapshot refs)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(refs);
        if (Read(row, out var decided) is not { } filed)
        {
            return InheritedOutcome.Of(decided);
        }

        var levels = new List<int?>();
        foreach (var parent in filed.Parents)
        {
            var fact = FactOf(parent, filed, refs);
            if (fact.State == FactState.Absent)
            {
                return InheritedOutcome.Of(CheckResult.Reject(InheritedAccessPermissionCheck.ParentNotFoundCode, parent.Column,
                    $"The record '{parent.Column}' of a {_table} names was not found; load the records others are filed under first."));
            }

            if (!fact.TryGetValue(out var given))
            {
                if (IsCopiedFromAnother(parent, filed, refs))
                {
                    continue;
                }

                return InheritedOutcome.Of(Undecided(parent.Column, $"what the record '{parent.Column}' names gives it was not loaded"));
            }

            switch (given.State)
            {
                case InheritedPermissionState.Found:
                    levels.Add(given.Level);
                    break;
                case InheritedPermissionState.NoParent when parent.Table == RecordFilingLookups.ThreadTable:
                    break;
                default:
                    return InheritedOutcome.Of(Undecided(parent.Column,
                        $"the Access Permission of the records above the one '{parent.Column}' names could not be told"));
            }
        }

        if (levels.Count == 0)
        {
            return InheritedOutcome.Accepted([]);
        }

        return AccessPermissionLevels.MostRestrictive(levels) is { } level
            ? Settle(row, filed, level)
            : InheritedOutcome.Of(Undecided(LevelColumn, "a record it is filed under gives it no known level"));
    }

    /// <summary>What the row must hold, given that its parents give it <paramref name="level"/>.</summary>
    private InheritedOutcome Settle(InvariantRow row, Filed filed, int level)
    {
        var derived = new Dictionary<string, object?>(StringComparer.Ordinal);
        var held = level;
        if (Supplies(row, LevelColumn))
        {
            // The derivation's own value on the second reading. No source supplies one (ColumnSupplyCheck).
            if (row.Row[LevelColumn] is not OptionSetValue { Value: var supplied } || supplied != level)
            {
                return InheritedOutcome.Of(Differs($"'{LevelColumn}' of a {_table} is not the level the records it is filed under give it; "
                    + "omit it."));
            }
        }
        else
        {
            var stored = row.Operation.ReadStored(LevelColumn);
            switch (stored.State)
            {
                case StoredValueState.KnownEmpty:
                    derived[LevelColumn] = new OptionSetValue(level);
                    break;
                case StoredValueState.Known when stored.Value is OptionSetValue { Value: var current }
                                                 && AccessPermissionLevels.RankOf(current) >= 0:
                    if (AccessPermissionLevels.RankOf(current) < AccessPermissionLevels.RankOf(level))
                    {
                        return InheritedOutcome.Of(Differs(
                            $"The stored '{LevelColumn}' of a {_table} is less strict than the records it is now filed under give it, "
                            + "and a load never overwrites it; correct the stored record in Spaarke first."));
                    }

                    held = current;
                    break;
                case StoredValueState.Known:
                    return InheritedOutcome.Of(Undecided(LevelColumn, $"its stored '{LevelColumn}' is no known level"));
                default:
                    return InheritedOutcome.Of(Undecided(LevelColumn, $"the stored value of '{LevelColumn}' was not read"));
            }
        }

        if (!_recordsOwnNarrowing)
        {
            return InheritedOutcome.Accepted(derived);
        }

        var plain = AccessInheritanceText.PlainInherited(filed.Parents.Select(p => (p.Table, p.Id)).ToList(), level);
        if (Supplies(row, RecordColumn))
        {
            return row.Row[RecordColumn] is string text && text == plain
                ? InheritedOutcome.Accepted(derived)
                : InheritedOutcome.Of(CheckResult.Reject(InheritedAccessPermissionCheck.DiffersCode, RecordColumn,
                    $"'{RecordColumn}' of a {_table} is not the record Spaarke writes for a row that only inherits; omit it."));
        }

        switch (row.Operation.ReadStored(RecordColumn).State)
        {
            case StoredValueState.Unread:
                return InheritedOutcome.Of(Undecided(RecordColumn, $"the stored value of '{RecordColumn}' was not read"));
            case StoredValueState.KnownEmpty when held == level:
                derived[RecordColumn] = plain;
                break;
        }

        return InheritedOutcome.Accepted(derived);
    }

    /// <summary>What was loaded for <paramref name="parent"/>, under its table and id or under the pair that names it.</summary>
    private static FactLookup<InheritedPermission> FactOf(Parent parent, Filed filed, IReferenceSnapshot refs)
    {
        var fact = refs.Lookup(InheritedPermission.Fact, KeyOf(parent));
        return !fact.IsLoaded && filed.Pair.Shape == RegardingPairShape.Whole && filed.Pair.RecordId == parent.Id
            ? refs.Lookup(InheritedPermission.Fact, KeyOf(filed.Pair))
            : fact;
    }

    /// <summary>Whether <paramref name="parent"/> is the core record of another parent of the row, whose own answer was loaded, so
    /// that answer already holds what <paramref name="parent"/> gives.</summary>
    private static bool IsCopiedFromAnother(Parent parent, Filed filed, IReferenceSnapshot refs) =>
        filed.Parents.Any(source =>
            refs.Lookup(InheritedPermission.Fact, KeyOf(source)).IsLoaded
            && refs.Lookup(CoreAncestorStampCheck.IntermediateRow, CoreAncestorStampCheck.IntermediateKey(source.Table, source.Id))
                .TryGetValue(out var intermediate)
            && intermediate is { Kind: CoreAncestorRowKind.Derived }
            && intermediate.Stamps.Any(s => s.RecordId == parent.Id
                && string.Equals(s.EntityType, parent.Table, StringComparison.OrdinalIgnoreCase)));

    /// <summary>The row's filing parents and pair, merged; or null with the result when there is nothing more to judge.</summary>
    private Filed? Read(InvariantRow row, out CheckResult decided)
    {
        decided = CheckResult.Accept;
        if (row.Operation.Kind == InvariantOperationKind.Update && !_moves.Any(column => Supplies(row, column)))
        {
            return null;
        }

        var parents = new List<Parent>();
        foreach (var (column, target) in _filing)
        {
            if (!TryMerge(row, column, out var value))
            {
                decided = Undecided(column, $"the stored value of '{column}' was not read");
                return null;
            }

            if (value is null)
            {
                continue;
            }

            if (value is not EntityReference reference || reference.Id == Guid.Empty)
            {
                decided = Undecided(column, $"'{column}' is not a reference to a record by its id");
                return null;
            }

            parents.Add(new Parent(column, target, reference.Id));
        }

        if (!_holdsPair)
        {
            return new Filed(parents, default);
        }

        if (!TryMerge(row, TypeColumn, out var type))
        {
            decided = Undecided(TypeColumn, $"the stored value of '{TypeColumn}' was not read");
            return null;
        }

        if (!TryMerge(row, IdColumn, out var id))
        {
            decided = Undecided(IdColumn, $"the stored value of '{IdColumn}' was not read");
            return null;
        }

        // A pair that is not whole, or that names a record no lookup holds after the stamp derivation, is judged by rows NEW-7 and 4.
        return new Filed(parents, RegardingPair.Of(type, id));
    }

    /// <summary>The value the row will hold: the payload's when supplied, else the stored one. False when that was not read.</summary>
    private static bool TryMerge(InvariantRow row, string column, out object? value)
    {
        if (Supplies(row, column))
        {
            value = row.Row[column];
            return true;
        }

        var stored = row.Operation.ReadStored(column);
        value = stored.Value;
        return stored.State != StoredValueState.Unread;
    }

    private static bool Supplies(InvariantRow row, string column) =>
        row.Row.Attributes.TryGetValue(column, out var value) && RowSupply.IsSupplied(value);

    private static InheritedPermissionKey KeyOf(Parent parent) => InheritedPermissionKey.OfRecord(parent.Table, parent.Id);

    private static InheritedPermissionKey KeyOf(RegardingPair pair) => InheritedPermissionKey.OfPair(pair.TypeId, pair.RecordId);

    private static CheckResult Differs(string reason) =>
        CheckResult.Reject(InheritedAccessPermissionCheck.DiffersCode, LevelColumn, reason);

    private CheckResult Undecided(string column, string why) =>
        CheckResult.Reject(InheritedAccessPermissionCheck.UndecidedCode, column,
            $"Spaarke could not tell the Access Permission this {_table} inherits: {why}. It is not written.");

    private readonly record struct Parent(string Column, string Table, Guid Id);

    private sealed record Filed(IReadOnlyList<Parent> Parents, RegardingPair Pair);
}

/// <summary>An <see cref="InheritedAccessPermissionJudgment"/>: the check's result and, when accepted, the values to fill.</summary>
internal sealed record InheritedOutcome(CheckResult Result, IReadOnlyDictionary<string, object?> Derived)
{
    /// <summary>A result with nothing to fill: a refusal, or a row that is not judged.</summary>
    internal static InheritedOutcome Of(CheckResult result) => new(result, new Dictionary<string, object?>());

    /// <summary>Accepted, filling <paramref name="derived"/>.</summary>
    internal static InheritedOutcome Accepted(Dictionary<string, object?> derived) => new(CheckResult.Accept, derived);
}
