using System.Collections.Frozen;
using Microsoft.Xrm.Sdk;

namespace Spaarke.Dataverse.Invariants;

/// <summary>
/// The one judgment of contract row 4 (invariant I-1, the core-ancestor stamp) on the bulk path, which both
/// <see cref="CoreAncestorStampDerivation"/> and <see cref="CoreAncestorStampCheck"/> use (spaarke-data-onboarding-r1 task 015
/// slice 4d-2): what one row's filing columns require of its <c>sprk_regarding{core}</c> columns. Pure: the row and the
/// snapshot only.
/// </summary>
/// <remarks>
/// <para><b>Filing columns.</b> The table's stamp sources (<see cref="CoreAncestorTaxonomy.StampSourceColumns"/>), its core
/// ancestor columns (<see cref="RecordColumnSets.R1CoreAncestorColumns"/>), its party columns
/// (<see cref="CoreAncestorTaxonomy.PartyRegardingColumns"/>), the regarding lookups it does not support
/// (<see cref="RecordColumnSets.R1UnsupportedRegardingLookups"/>), the regarding pair and, on a communication, the private
/// reference columns. Each is the payload's value when supplied (<see cref="RowSupply.IsSupplied"/>), else the stored one
/// (<see cref="InvariantOperation.ReadStored"/>). An Update whose payload supplies none of them is not judged. A stored value that
/// was not read, and a lookup that is not a reference with an id (an alternate-key reference included, which
/// <see cref="CoreAncestorTaxonomy.ClassifyStampSource"/> would read as not set), leave the row undecided.</para>
/// <para><b>Order.</b> (1) The record type of every whole regarding pair is read first
/// (<see cref="RegardingRecordUrlCheck.RecordTypeTable"/>). When typed lookups (source, core or party) hold the pair's id, one of
/// them must be for the table the type names. (2) A row holding an unsupported regarding lookup is refused. (3) A whole pair whose
/// id no typed lookup holds is resolved from that table. A core table whose column is empty, on a row with no
/// other core column, is filled from the pair's id (a private message is not: it holds no core ancestor). A held column is never
/// overwritten. A table this child has a typed lookup for, and any other table, refuse. (4) An Update whose pair id is not the
/// stored pair's (none stored included) is refused when it keeps a stored core column that names another record than the pair's,
/// whatever the row is filed under. (5) The filled row is classified by
/// <see cref="CoreAncestorTaxonomy.ClassifyStampSource"/>. (6) A row filed under an intermediate must hold exactly that
/// intermediate's root (<see cref="CoreAncestorStampCheck.IntermediateRow"/>) in each core column the intermediate can carry; the
/// other core columns are left alone.</para>
/// <para><b>A pair that is not whole</b> in the payload is contract row NEW-7's (<see cref="TypeOnlyRegardingPairCheck"/>, which
/// runs before this): nothing is derived from it. NEW-7 reads the payload only, so on a judged Update whose payload does not
/// supply both halves, a merged pair with a half missing or unusable is undecided here. So is a pair bound by alternate key on a
/// row filed under no intermediate.</para>
/// <para><b>Facts.</b> <see cref="FactsNeeded"/> and <see cref="Judge"/> share the reading, so every key read was asked. A row
/// can need both facts: the type of its pair and the intermediate it is filed under. A refused row may leave one unread.</para>
/// <para><b>No value leaves it.</b> A reason names columns, never an id, a record type's table or another row value.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: <c>ClassifyStampSource</c> (which record the stamp is copied
/// from) and <c>CoreAncestorStamps.Apply</c> (what the table cannot hold), both called here; the BFF's
/// <c>CoreAncestorRestamper.PlanStamp</c>, which compares a read row with a read source. Extension: the BFF's members read
/// Dataverse, clear values and live where the job cannot reference them; no shared member says what a supplied row must hold.
/// Cost of doing nothing: a load would write records with no stamp, or a supplied stamp naming another matter, which grants the
/// wrong people access.</para>
/// </remarks>
internal sealed class CoreAncestorStampJudgment
{
    private const string TypeColumn = RecordColumnSets.RegardingPairTypeColumn;

    private const string IdColumn = RecordColumnSets.RegardingPairIdColumn;

    private readonly string _table;
    private readonly IReadOnlySet<string> _stampColumns;
    private readonly IReadOnlyList<(string Column, string Target)> _sources;
    private readonly IReadOnlyList<(string Column, string Target)> _parties;
    private readonly IReadOnlyList<string> _coreColumns;
    private readonly IReadOnlyList<string> _unsupported;

    /// <summary>Every lookup that can hold the record the pair names (source, core, party), with the table it is for.</summary>
    private readonly IReadOnlyList<(string Column, string Target)> _typed;

    /// <summary>Every filing column but the pair: the values that must be a reference with an id.</summary>
    private readonly IReadOnlyList<string> _lookups;

    /// <summary>The judgment for <paramref name="table"/>, a stamped child table that holds
    /// <paramref name="stampColumns"/> of the four core ancestor columns.</summary>
    internal CoreAncestorStampJudgment(string table, IReadOnlySet<string> stampColumns)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        ArgumentNullException.ThrowIfNull(stampColumns);
        _table = table.ToLowerInvariant();
        if (!CoreAncestorTaxonomy.StampSourceColumns.TryGetValue(_table, out var sources))
        {
            throw new ArgumentException($"'{table}' is not a table that carries a core ancestor stamp.", nameof(table));
        }

        _unsupported = RecordColumnSets.R1UnsupportedRegardingLookups[_table].Order(StringComparer.Ordinal).ToArray();
        _stampColumns = stampColumns;
        _sources = sources.Where(s => !_unsupported.Contains(s.Column)).Select(s => (s.Column, Target: s.Intermediate)).ToArray();
        _parties = CoreAncestorTaxonomy.PartyRegardingColumns.TryGetValue(_table, out var parties) ? parties : [];
        _coreColumns = CoreAncestorTaxonomy.CoreAncestorLookups
            .Select(l => l.LookupAttribute)
            .Where(stampColumns.Contains)
            .ToArray();
        _typed =
        [
            .. _sources,
            .. CoreAncestorTaxonomy.CoreAncestorLookups
                .Where(l => stampColumns.Contains(l.LookupAttribute))
                .Select(l => (Column: l.LookupAttribute, Target: l.EntityType)),
            .. _parties,
        ];
        _lookups =
        [
            .. _sources.Select(s => s.Column),
            .. _coreColumns,
            .. _parties.Select(p => p.Column),
            .. _table == PrivateMessageNeverFiledCheck.TableName ? PrivateContextReference.All : [],
        ];
    }

    /// <summary>Every column this judgment reads: supplying one on an Update can move what the row is filed under.</summary>
    internal IReadOnlyList<string> FilingColumns => [.. _lookups, .. _unsupported, TypeColumn, IdColumn];

    /// <summary>The facts <see cref="Judge"/> reads for <paramref name="row"/>.</summary>
    internal IReadOnlyList<ReferenceFactRequest> FactsNeeded(InvariantRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (Read(row, out _) is not { } merged)
        {
            return [];
        }

        var requests = new List<ReferenceFactRequest>(2);
        if (merged.Pair.Shape == RegardingPairShape.Whole)
        {
            requests.Add(RegardingRecordUrlCheck.RecordTypeTable.For(merged.Pair.TypeId));
        }

        if (Classify(merged.Row) is { Kind: StampSourceKind.Source, Source: { } source })
        {
            requests.Add(CoreAncestorStampCheck.IntermediateRow.For(
                CoreAncestorStampCheck.IntermediateKey(source.Intermediate, source.Id)));
        }

        return requests;
    }

    /// <summary>The judgment of <paramref name="row"/>: a refusal, or accepted with the core columns to fill.</summary>
    internal StampOutcome Judge(InvariantRow row, IReferenceSnapshot refs)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(refs);
        if (Read(row, out var decided) is not { } merged)
        {
            return StampOutcome.Of(decided);
        }

        // The pair's type, before anything else is made of the row: a wrong type is never reported as something else.
        var named = string.Empty;
        if (merged.Pair.Shape == RegardingPairShape.Whole)
        {
            var fact = refs.Lookup(RegardingRecordUrlCheck.RecordTypeTable, merged.Pair.TypeId);
            named = fact.State == FactState.Present ? fact.Value?.Trim().ToLowerInvariant() ?? string.Empty : string.Empty;
            if (named.Length == 0)
            {
                return StampOutcome.Of(Undecided(TypeColumn, $"the table its regarding type ('{TypeColumn}') names is not known"));
            }

            if (merged.HeldBy.Count > 0 && !merged.HeldBy.Contains(named))
            {
                return StampOutcome.Of(Refuse(CoreAncestorStampCheck.InconsistentPairCode, TypeColumn,
                    $"The regarding type ('{TypeColumn}') of a {_table} names another kind of record than the lookup that holds "
                    + $"the record of its regarding pair ('{IdColumn}'); they must agree."));
            }
        }

        if (merged.Unsupported is { } unsupported)
        {
            return StampOutcome.Of(Refuse(CoreAncestorStampCheck.UnsupportedRegardingTableCode, unsupported,
                $"A load does not support '{unsupported}' on a {_table}, so who may see it cannot be told. It is not written.",
                isLasting: Supplies(OwnerJudgment.AsHandedIn(row), unsupported)));
        }

        var derived = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (merged.ResolvesThePair && ResolvePair(row, merged, named, derived) is { } refused)
        {
            return StampOutcome.Of(refused);
        }

        if (LeftBehind(row, merged, derived) is { } left)
        {
            return StampOutcome.Of(left);
        }

        var decision = Classify(merged.Row);
        return decision.Kind switch
        {
            StampSourceKind.AmbiguousSource => StampOutcome.Of(Refuse(
                CoreAncestorStampCheck.AmbiguousSourceCode, decision.Carriers[0].Column,
                $"A {_table} is filed under more than one record ({Quoted(decision.Carriers.Select(c => c.Column))}) and its "
                + $"regarding pair ('{IdColumn}') does not say which one; name it in the pair, or send only one of them.",
                isLasting: row.Operation.Kind == InvariantOperationKind.Create)), // a stored link or pair can change
            StampSourceKind.InconsistentPair => StampOutcome.Of(InconsistentPair()),
            StampSourceKind.DirectRootLink => StampOutcome.Accepted(derived),
            StampSourceKind.NotFiledUnderAnIntermediate => merged.Pair.Shape == RegardingPairShape.Undecided
                ? StampOutcome.Of(Undecided(TypeColumn, $"its regarding type ('{TypeColumn}') is not named by its id alone"))
                : StampOutcome.Accepted(derived),
            StampSourceKind.Source => CompareWithSource(row, merged, decision.Source!, refs, derived),
            _ => StampOutcome.Of(Undecided(null, "which record it is filed under could not be told")),
        };
    }

    /// <summary>The stamps <see cref="Judge"/> compares the row with, when the record <paramref name="id"/> of <paramref name="table"/> is
    /// the one they are copied from; not loaded when it is not, or an Update does not move the filing.</summary>
    internal FactLookup<CoreAncestorRowDerivation> AnswerFrom(InvariantRow row, string table, Guid id, IReferenceSnapshot refs) =>
        Read(row, out _) is { } merged
        && Classify(merged.Row) is { Kind: StampSourceKind.Source, Source: { } source }
        && source.Id == id
        && string.Equals(source.Intermediate, table, StringComparison.OrdinalIgnoreCase)
            ? refs.Lookup(CoreAncestorStampCheck.IntermediateRow, CoreAncestorStampCheck.IntermediateKey(source.Intermediate, source.Id))
            : FactLookup<CoreAncestorRowDerivation>.NotLoaded;

    private StampSourceDecision Classify(Entity merged) =>
        CoreAncestorTaxonomy.ClassifyStampSource(_table, merged, _parties.Select(p => p.Column));

    /// <summary>The row's filing columns, merged; or null with the result when there is nothing more to judge.</summary>
    private Merged? Read(InvariantRow row, out CheckResult decided)
    {
        decided = CheckResult.Accept;
        var filing = FilingColumns;
        if (row.Operation.Kind == InvariantOperationKind.Update && !filing.Any(column => Supplies(row, column)))
        {
            return null;
        }

        var values = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var column in filing)
        {
            if (Supplies(row, column))
            {
                values[column] = row.Row[column];
                continue;
            }

            var stored = row.Operation.ReadStored(column);
            if (stored.State == StoredValueState.Unread)
            {
                decided = Undecided(column, $"the stored value of '{column}' was not read");
                return null;
            }

            values[column] = stored.Value;
        }

        // Scratch, never written: no table name, so the create census does not read it as a create.
        var merged = new Entity();
        foreach (var column in _lookups)
        {
            if (values[column] is not { } value)
            {
                continue;
            }

            if (value is not EntityReference reference || !RegardingPair.NamesById(reference))
            {
                decided = Undecided(column, $"'{column}' is not a reference to a record by its id alone");
                return null;
            }

            merged[column] = reference;
        }

        if (!RegardingPair.TryIdText(values[IdColumn], out var idText))
        {
            decided = Undecided(IdColumn, $"'{IdColumn}' is not text");
            return null;
        }

        if (idText is not null)
        {
            merged[IdColumn] = idText;
        }

        var pair = RegardingPair.Of(values[TypeColumn], values[IdColumn]);
        if (row.Operation.Kind == InvariantOperationKind.Update
            && !(Supplies(row, TypeColumn) && Supplies(row, IdColumn))
            && FaultOf(pair) is { } fault)
        {
            decided = Undecided(fault,
                $"its regarding pair, with the stored values, is not a whole one; send both '{TypeColumn}' and '{IdColumn}'");
            return null;
        }

        string[] heldBy = pair.Shape == RegardingPairShape.Whole
            ? _typed.Where(l => Held(merged, l.Column)?.Id == pair.RecordId).Select(l => l.Target).ToArray()
            : [];

        return new Merged(
            merged,
            pair,
            CoreAncestorTaxonomy.IsPrivateMessage(_table, merged),
            heldBy,
            _unsupported.FirstOrDefault(column => values[column] is not null));
    }

    /// <summary>
    /// Step (3): the pair names a record of <paramref name="target"/> that none of the row's typed lookups holds. Returns the
    /// refusal, or null after filling the core column (on <paramref name="merged"/> and in <paramref name="derived"/>).
    /// </summary>
    private CheckResult? ResolvePair(
        InvariantRow row, Merged merged, string target, Dictionary<string, object?> derived)
    {
        var core = CoreAncestorTaxonomy.CoreAncestorLookups.FirstOrDefault(l => l.EntityType == target).LookupAttribute;
        if (core is not null && !_unsupported.Contains(core))
        {
            if (!_stampColumns.Contains(core))
            {
                return Unstampable(core);
            }

            if (Held(merged.Row, core) is not null)
            {
                // It holds another record than the pair's. It is never overwritten.
                return Supplies(row, core)
                    ? Refuse(CoreAncestorStampCheck.StampMismatchCode, core,
                        $"'{core}' of a {_table} names another record than its regarding pair ('{IdColumn}') does; they must agree.")
                    : Refuse(CoreAncestorStampCheck.StoredStampDiffersCode, core,
                        $"The stored '{core}' of a {_table} names another record than its regarding pair ('{IdColumn}') does; "
                        + $"send '{core}' with it.");
            }

            var others = _coreColumns.Where(column => Held(merged.Row, column) is not null).ToArray();
            if (others.Length > 0)
            {
                var stored = others.Where(column => !Supplies(row, column)).ToArray();
                return Refuse(CoreAncestorStampCheck.StampMismatchCode, others[0],
                    $"The regarding pair ('{IdColumn}') of a {_table} names a record '{core}' should hold, while '{others[0]}' "
                    + "holds another; "
                    + (stored.Length == 0
                        ? $"send '{core}' as well if both are meant."
                        : $"if both are meant, send '{core}' and send the stored {Quoted(stored)} again too."));
            }

            if (!merged.IsPrivate)
            {
                var reference = new EntityReference(target, merged.Pair.RecordId);
                merged.Row[core] = reference;
                derived[core] = reference;
            }

            return null;
        }

        var typed = _sources.Concat(_parties).FirstOrDefault(l => l.Target == target).Column;
        if (typed is null)
        {
            return Refuse(CoreAncestorStampCheck.UnsupportedRegardingTableCode, TypeColumn,
                $"The regarding type ('{TypeColumn}') of a {_table} names a kind of record no lookup a load supports on it can "
                + "hold, so it is not written.");
        }

        return Held(merged.Row, typed) is null
            ? Refuse(CoreAncestorStampCheck.TypedLookupMissingCode, typed,
                $"The regarding pair ('{IdColumn}') of a {_table} names a record its lookup '{typed}' should hold; send "
                + $"'{typed}' with it.")
            : InconsistentPair();
    }

    /// <summary>
    /// Step (4): an Update that moves the pair keeps no stored core column of another record. Returns the refusal, or null. A
    /// column the payload supplies, one filled from the pair and one naming the pair's own record are not kept ones.
    /// </summary>
    private CheckResult? LeftBehind(InvariantRow row, Merged merged, IReadOnlyDictionary<string, object?> derived)
    {
        if (row.Operation.Kind != InvariantOperationKind.Update || merged.Pair.Shape != RegardingPairShape.Whole)
        {
            return null;
        }

        var left = _coreColumns.FirstOrDefault(column => !Supplies(row, column) && !derived.ContainsKey(column)
            && Held(merged.Row, column) is { } held && held.Id != merged.Pair.RecordId);
        if (left is null)
        {
            return null;
        }

        var stored = row.Operation.ReadStored(IdColumn);
        if (stored.State == StoredValueState.Unread)
        {
            return Undecided(IdColumn, $"the stored value of '{IdColumn}' was not read");
        }

        return RegardingPair.TryReadId(stored.Value, out var previous) && previous == merged.Pair.RecordId
            ? null
            : Refuse(CoreAncestorStampCheck.StoredStampDiffersCode, left,
                $"The stored '{left}' of a {_table} was stored for another regarding record than '{IdColumn}' now names; send "
                + "that lookup again if it is meant, and otherwise correct the stored record outside the load, because a load "
                + "never clears a value.");
    }

    /// <summary>Step (6): each core column the intermediate can carry holds its root, or nothing.</summary>
    private StampOutcome CompareWithSource(
        InvariantRow row,
        Merged merged,
        StampSourceLink source,
        IReferenceSnapshot refs,
        Dictionary<string, object?> derived)
    {
        var fact = refs.Lookup(
            CoreAncestorStampCheck.IntermediateRow, CoreAncestorStampCheck.IntermediateKey(source.Intermediate, source.Id));
        if (fact.State == FactState.Absent)
        {
            return StampOutcome.Of(Refuse(CoreAncestorStampCheck.SourceNotFoundCode, source.Column,
                $"The record '{source.Column}' of a {_table} names was not found; load the records others are filed under first."));
        }

        if (fact.State != FactState.Present || fact.Value is not { } intermediate)
        {
            return StampOutcome.Of(Undecided(source.Column, $"the record '{source.Column}' names was not loaded"));
        }

        IReadOnlyList<CoreAncestorStamp> stamps;
        switch (intermediate.Kind)
        {
            case CoreAncestorRowKind.Derived:
                stamps = intermediate.Stamps;
                break;
            case CoreAncestorRowKind.PrivateMessage or CoreAncestorRowKind.NoStamp:
                stamps = [];
                break;
            case CoreAncestorRowKind.ConflictingRoot or CoreAncestorRowKind.MoreThanOneRoot:
                return StampOutcome.Of(Refuse(CoreAncestorStampCheck.SourceRootUnknownCode, source.Column,
                    $"The record '{source.Column}' of a {_table} names does not say which single record it belongs to; correct "
                    + "it first."));
            default:
                return StampOutcome.Of(Undecided(source.Column, $"what the record '{source.Column}' names holds is not understood"));
        }

        var carriable = CoreAncestorTaxonomy.CarriableRootTypes(source.Intermediate);
        var expected = new Dictionary<string, EntityReference>(StringComparer.Ordinal);
        var unstampable = CoreAncestorStamps.Apply(
            merged.IsPrivate ? [] : stamps.Where(s => carriable.Contains(s.EntityType)),
            _stampColumns,
            skipEntityType: null,
            (column, reference) => expected[column] = reference);
        if (unstampable.Count > 0)
        {
            return StampOutcome.Of(Unstampable(unstampable[0].LookupAttribute));
        }

        foreach (var column in CoreAncestorTaxonomy.CoreAncestorLookups
                     .Where(l => carriable.Contains(l.EntityType) && _stampColumns.Contains(l.LookupAttribute))
                     .Select(l => l.LookupAttribute))
        {
            var want = expected.GetValueOrDefault(column);
            var held = Held(merged.Row, column);
            if (held is null)
            {
                if (want is not null)
                {
                    derived[column] = want;
                }

                continue;
            }

            if (want is not null && held.Id == want.Id)
            {
                continue;
            }

            if (Supplies(row, column))
            {
                return StampOutcome.Of(Refuse(CoreAncestorStampCheck.StampMismatchCode, column,
                    $"'{column}' of a {_table} does not match the record it is filed under ('{source.Column}'); "
                    + (want is null
                        ? "that record gives it none, so omit it; a stored value is corrected in Spaarke, not by a load."
                        : "omit it: Spaarke fills an empty one, and a different stored value is corrected in Spaarke, not by a load.")));
            }

            return StampOutcome.Of(Refuse(CoreAncestorStampCheck.StoredStampDiffersCode, column,
                $"The stored '{column}' of a {_table} does not match the record it is filed under ('{source.Column}'); "
                + (want is null
                    ? "that record gives it none and a load cannot clear it, so correct it in Spaarke first."
                    : $"send '{column}' as well.")));
        }

        return StampOutcome.Accepted(derived);
    }

    private static bool Supplies(InvariantRow row, string column) =>
        row.Row.Attributes.TryGetValue(column, out var value) && RowSupply.IsSupplied(value);

    private static EntityReference? Held(Entity merged, string column) => merged.GetAttributeValue<EntityReference>(column);

    /// <summary>The column a pair that is not whole is faulted on (the missing half, or the one that names nothing); null for any
    /// other pair.</summary>
    private static string? FaultOf(RegardingPair pair) => pair.Shape switch
    {
        RegardingPairShape.TypeOnly => IdColumn,
        RegardingPairShape.IdOnly => TypeColumn,
        RegardingPairShape.Unusable => pair.FaultColumn,
        _ => null,
    };

    private static string Quoted(IEnumerable<string> columns) => string.Join(", ", columns.Select(c => $"'{c}'"));

    private static CheckResult Refuse(string code, string? column, string reason, bool isLasting = false) =>
        CheckResult.Reject(code, column, reason, isLasting);

    private CheckResult Undecided(string? column, string why) =>
        Refuse(CoreAncestorStampCheck.UndecidedCode, column,
            $"Spaarke could not judge which record this {_table} belongs to: {why}. It is not written.");

    private CheckResult InconsistentPair() =>
        Refuse(CoreAncestorStampCheck.InconsistentPairCode, IdColumn,
            $"The regarding pair ('{IdColumn}') of a {_table} names a record the row's lookups do not hold; they must agree.");

    private CheckResult Unstampable(string column) =>
        Refuse(CoreAncestorStampCheck.UnstampableCode, column,
            $"A {_table} has no column '{column}' for the record it belongs to, so who may see it would be lost. It is not written.");

    /// <summary>The filing columns as the row will hold them: the pair, the tables of the typed lookups that hold its id, and
    /// the first unsupported regarding lookup that is set.</summary>
    private sealed record Merged(
        Entity Row, RegardingPair Pair, bool IsPrivate, IReadOnlyList<string> HeldBy, string? Unsupported)
    {
        /// <summary>Whether the pair names a record no typed lookup of the row holds.</summary>
        public bool ResolvesThePair => Pair.Shape == RegardingPairShape.Whole && HeldBy.Count == 0;
    }
}

/// <summary>A <see cref="CoreAncestorStampJudgment"/>: the check's result and, when accepted, the columns to fill.</summary>
internal sealed record StampOutcome(CheckResult Result, IReadOnlyDictionary<string, object?> Derived)
{
    private static readonly IReadOnlyDictionary<string, object?> Nothing = FrozenDictionary<string, object?>.Empty;

    /// <summary>A result with nothing to fill: a refusal, or a row that is not judged.</summary>
    internal static StampOutcome Of(CheckResult result) => new(result, Nothing);

    /// <summary>Accepted, filling <paramref name="derived"/>.</summary>
    internal static StampOutcome Accepted(IReadOnlyDictionary<string, object?> derived) => new(CheckResult.Accept, derived);
}
