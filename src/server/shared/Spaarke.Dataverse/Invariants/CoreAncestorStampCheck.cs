namespace Spaarke.Dataverse.Invariants;

/// <summary>
/// Contract row 4, invariant I-1, on the bulk path (spaarke-data-onboarding-r1 task 015 slice 4d-2): a row's
/// <c>sprk_regarding{core}</c> columns must hold the core record it belongs to, on <c>sprk_event</c> and
/// <c>sprk_communication</c> (<see cref="RecordColumnSets.R1CoreAncestorColumns"/>). The rule is
/// <c>CoreAncestorStampJudgment</c>, which <see cref="CoreAncestorStampDerivation"/> shares; this check refuses with it. It runs on
/// the row with the derived values applied, so a row the derivation filled is judged the same way and passes.
/// </summary>
/// <remarks>
/// <para><b>Stated differences from the BFF (bulk only, outside the parity corpus).</b></para>
/// <list type="bullet">
/// <item>A stale or wrong stamp: the BFF's <c>CoreAncestorRestamper</c> clears or replaces it; a load refuses it, because a check
/// never changes a row and the bulk writer cannot send a clear.</item>
/// <item>A regarding pair with no typed lookup naming a core record: a load FILLS the core column from the pair. No BFF code fills
/// a lookup from the pair; the BFF's writers write the two together.</item>
/// <item>A regarding pair naming a record no typed lookup of the row holds, of a kind that is not core: refused.</item>
/// <item>A regarding pair whose type names another table than the typed lookup that holds its id: refused. The BFF does not
/// compare the two.</item>
/// <item>A regarding lookup the rule does not support (<see cref="RecordColumnSets.R1UnsupportedRegardingLookups"/>): refused.
/// The BFF ignores it.</item>
/// <item>An Update that moves the regarding pair and keeps a stored core column of another record: the BFF clears or replaces the
/// stale stamp; a load refuses it.</item>
/// <item>A row is judged against its parent as stored before the chunk, so a parent and its child never belong in the same
/// chunk.</item>
/// <item>Re-filing a parent in a load does not restamp its children; the reconciliation job does that later.</item>
/// </list>
/// <para><b>Order.</b> <see cref="Order"/> 260: after the pair (240) and its URL (250), before the private message rule
/// (270).</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: the BFF's <c>CoreAncestorResolver</c> derivation and
/// <c>CoreAncestorRestamper</c>, which read Dataverse. Extension: the job cannot reference the BFF; the pure rules are shared
/// (<see cref="CoreAncestorTaxonomy"/>) and this entry applies them to a supplied row. Cost of doing nothing: a loaded event or
/// communication would be invisible to the people with access to its matter, or visible to the wrong ones.</para>
/// </remarks>
public sealed class CoreAncestorStampCheck : IRowCheck
{
    /// <summary>The invariant's name (contract row 4, I-1), shared with <see cref="CoreAncestorStampDerivation"/>.</summary>
    public const string InvariantName = "CoreAncestorStamp";

    /// <summary>Its position among a table's checks: after row NEW-8 (<see cref="RegardingRecordUrlCheck.Order"/>).</summary>
    public const int Order = 260;

    /// <summary>More than one intermediate lookup is set and the pair does not say which one.</summary>
    public const string AmbiguousSourceCode = "invariant.I-1.ambiguous_source";

    /// <summary>The regarding pair names a record the row's lookups do not hold, or another kind of record than the lookup
    /// that holds it.</summary>
    public const string InconsistentPairCode = "invariant.I-1.inconsistent_pair";

    /// <summary>The record the row is filed under does not exist.</summary>
    public const string SourceNotFoundCode = "invariant.I-1.source_not_found";

    /// <summary>The record the row is filed under does not say which single core record it belongs to.</summary>
    public const string SourceRootUnknownCode = "invariant.I-1.source_root_unknown";

    /// <summary>A supplied core column does not match the record the row belongs to.</summary>
    public const string StampMismatchCode = "invariant.I-1.stamp_mismatch";

    /// <summary>A stored core column the payload does not replace does not match the record the row belongs to.</summary>
    public const string StoredStampDiffersCode = "invariant.I-1.stored_stamp_differs";

    /// <summary>The pair names a record of a kind the row has a lookup for, and that lookup is empty.</summary>
    public const string TypedLookupMissingCode = "invariant.I-1.typed_lookup_missing";

    /// <summary>The pair names a kind of record no lookup of the table this rule reads can hold, or the row holds a regarding
    /// lookup the rule does not support.</summary>
    public const string UnsupportedRegardingTableCode = "invariant.I-1.regarding_table_unsupported";

    /// <summary>The table has no column for a core record the row belongs to (FR-26: a finding, never dropped).</summary>
    public const string UnstampableCode = "invariant.I-1.unstampable";

    /// <summary>The check cannot decide (a value was not read or a fact was not loaded): refused.</summary>
    public const string UndecidedCode = "invariant.I-1.undecided";

    /// <summary>
    /// The fact "what does this intermediate's row say its core record is": the onboarding job's loader reads the row's root
    /// columns and calls <see cref="CoreAncestorTaxonomy.DeriveStampsFromRow"/>. No row is <see cref="FactState.Absent"/>.
    /// </summary>
    public static readonly ReferenceFactKind<IntermediateRowKey, CoreAncestorRowDerivation> IntermediateRow =
        new("IntermediateRow", IntermediateRowKey.Comparer);

    private readonly CoreAncestorStampJudgment _judgment;

    /// <summary>The check for <paramref name="table"/>.</summary>
    /// <param name="table">The table the check is registered for: a key of <see cref="RecordColumnSets.R1CoreAncestorColumns"/>.</param>
    /// <exception cref="ArgumentException">The rule is not pinned for the table.</exception>
    public CoreAncestorStampCheck(string table)
        : this(table, ColumnsOf(table))
    {
    }

    /// <summary>The check over a given set of core columns (tests: a table that lacks one).</summary>
    internal CoreAncestorStampCheck(string table, IReadOnlySet<string> stampColumns) =>
        _judgment = new CoreAncestorStampJudgment(table, stampColumns);

    /// <inheritdoc />
    public string Name => InvariantName;

    /// <summary>The one key of <see cref="IntermediateRow"/>: the table lower-cased and the record's id. The judgment and the job's
    /// loader both build keys with it.</summary>
    public static IntermediateRowKey IntermediateKey(string table, Guid id)
    {
        ArgumentNullException.ThrowIfNull(table);
        return new IntermediateRowKey(table.ToLowerInvariant(), id);
    }

    /// <summary>The core columns pinned for <paramref name="table"/>.</summary>
    internal static IReadOnlySet<string> ColumnsOf(string table)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        return RecordColumnSets.R1CoreAncestorColumns.TryGetValue(table, out var columns)
            ? columns
            : throw new ArgumentException($"'{table}' is not an R1 table the core ancestor stamp is judged on.", nameof(table));
    }

    /// <inheritdoc />
    public IEnumerable<ReferenceFactRequest> FactsNeeded(InvariantRow row, InvariantWriteContext context) =>
        _judgment.FactsNeeded(row);

    /// <inheritdoc />
    public CheckResult Check(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs) =>
        _judgment.Judge(row, refs).Result;
}

/// <summary>
/// The key of <see cref="CoreAncestorStampCheck.IntermediateRow"/>: an intermediate's table and record id, as
/// <see cref="CoreAncestorStampCheck.IntermediateKey"/> builds them. Compared by <see cref="Comparer"/>.
/// </summary>
/// <param name="Table">The table, lower-cased.</param>
/// <param name="Id">The record. A fact key, never logged.</param>
public readonly record struct IntermediateRowKey(string Table, Guid Id)
{
    /// <summary>The fact kind's key comparer: the table ignoring case, and the id.</summary>
    public static IEqualityComparer<IntermediateRowKey> Comparer { get; } = new KeyComparer();

    private sealed class KeyComparer : IEqualityComparer<IntermediateRowKey>
    {
        public bool Equals(IntermediateRowKey x, IntermediateRowKey y) =>
            x.Id == y.Id && string.Equals(x.Table, y.Table, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode(IntermediateRowKey key) =>
            HashCode.Combine(key.Id, StringComparer.OrdinalIgnoreCase.GetHashCode(key.Table ?? string.Empty));
    }
}
