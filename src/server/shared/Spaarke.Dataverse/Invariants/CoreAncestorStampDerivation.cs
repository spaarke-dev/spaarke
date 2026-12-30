namespace Spaarke.Dataverse.Invariants;

/// <summary>
/// The derivation of contract row 4, invariant I-1 (spaarke-data-onboarding-r1 task 015 slice 4d-2): it fills the
/// <c>sprk_regarding{core}</c> columns of a <c>sprk_event</c> or <c>sprk_communication</c> from the record it is filed under, or
/// from a regarding pair that names a core record.
/// </summary>
/// <remarks>
/// <para><b>Values only.</b> The rule is <c>CoreAncestorStampJudgment</c>. This proposes values only when the judgment accepts
/// the row, and never rejects: a refused row gets nothing here, so contract rows 1, 2 and NEW-7 keep their own codes, and
/// <see cref="CoreAncestorStampCheck"/> refuses it after them. A column it fills is in the row the later checks see and in the
/// decision's derived values.</para>
/// <para><b>Stated differences from the BFF</b> are on <see cref="CoreAncestorStampCheck"/>. It declares no server-owned column:
/// none of the four is one on these tables.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: the BFF's <c>CoreAncestorResolver</c> and
/// <c>CoreAncestorRestamper</c>. Extension: they read Dataverse and live where the job cannot reference them. Cost of doing
/// nothing: every loaded record filed under an intermediate would have to carry its matter in the source file, and a missing one
/// would be refused.</para>
/// </remarks>
public sealed class CoreAncestorStampDerivation : IRowDerivation
{
    /// <summary>Its position among a table's derivations (a space of its own, so it shares the check's number).</summary>
    public const int Order = CoreAncestorStampCheck.Order;

    private readonly CoreAncestorStampJudgment _judgment;

    /// <summary>The derivation for <paramref name="table"/>.</summary>
    /// <param name="table">The table it is registered for: a key of <see cref="RecordColumnSets.R1CoreAncestorColumns"/>.</param>
    /// <exception cref="ArgumentException">The rule is not pinned for the table.</exception>
    public CoreAncestorStampDerivation(string table)
        : this(table, CoreAncestorStampCheck.ColumnsOf(table))
    {
    }

    /// <summary>The derivation over a given set of core columns (tests: a table that lacks one).</summary>
    internal CoreAncestorStampDerivation(string table, IReadOnlySet<string> stampColumns) =>
        _judgment = new CoreAncestorStampJudgment(table, stampColumns);

    /// <inheritdoc />
    public string Name => CoreAncestorStampCheck.InvariantName;

    /// <inheritdoc />
    public IEnumerable<ReferenceFactRequest> FactsNeeded(InvariantRow row, InvariantWriteContext context) =>
        _judgment.FactsNeeded(row);

    /// <inheritdoc />
    public DerivationResult Derive(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs)
    {
        var outcome = _judgment.Judge(row, refs);
        return outcome.Result.IsAccepted ? DerivationResult.Propose(outcome.Derived) : DerivationResult.None;
    }
}
