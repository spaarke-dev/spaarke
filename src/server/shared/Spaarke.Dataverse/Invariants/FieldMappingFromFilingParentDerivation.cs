using Spaarke.Dataverse.FieldMapping;

namespace Spaarke.Dataverse.Invariants;

/// <summary>
/// The derivation of contract row 3, invariant I-3 (spaarke-data-onboarding-r1 task 015 slice 4d-4): it fills the empty columns of a
/// loaded event, communication or document with what the active field-mapping rules copy from its filing parent, the assigned people and
/// firms included.
/// </summary>
/// <remarks>
/// <para><b>Values only.</b> The rule is <c>FieldMappingFromFilingParentJudgment</c>. This proposes values and never rejects:
/// <see cref="FieldMappingFromFilingParentCheck"/> refuses a row whose answer could not be told, after every earlier rule.</para>
/// <para><b>After the stamp and the level.</b> <see cref="Order"/> 290 is after both (260 and 280), so the source is found on the row's
/// final filing and a Restricted source is judged against its final level.</para>
/// <para><b>It declares no server-owned column</b>, and <see cref="RecordColumnSupply"/> names it for the assigned columns only.</para>
/// </remarks>
public sealed class FieldMappingFromFilingParentDerivation : IRowDerivation
{
    /// <summary>Its position among a table's derivations.</summary>
    public const int Order = 290;

    private readonly FieldMappingFromFilingParentJudgment _judgment;

    /// <summary>The derivation for <paramref name="table"/>.</summary>
    /// <param name="table">The table it is registered for: a key of <see cref="RecordFilingLookups.ByTable"/>.</param>
    /// <exception cref="ArgumentException">The rule does not apply to the table.</exception>
    public FieldMappingFromFilingParentDerivation(string table) => _judgment = new FieldMappingFromFilingParentJudgment(table);

    /// <inheritdoc />
    public string Name => FieldMappingFromFilingParentCheck.InvariantName;

    /// <inheritdoc />
    public IEnumerable<ReferenceFactRequest> FactsNeeded(InvariantRow row, InvariantWriteContext context) =>
        _judgment.FactsNeeded(row);

    /// <inheritdoc />
    public DerivationResult Derive(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs)
    {
        var fill = PlanFor(row, context, refs);
        var proposed = fill.Fill.ToDictionary(pair => pair.Key, object? (pair) => pair.Value, StringComparer.Ordinal);
        return DerivationResult.Propose(proposed) with { Fill = fill };
    }

    /// <summary>What <paramref name="row"/> gets from its filing parent, and what became of each rule target. Pure. The row is one the
    /// stamp and level derivations have run on, or a stored one.</summary>
    /// <remarks>The check of a finished batch asks with the operation the load used: what may be filled, and which columns may be set at all,
    /// differ between a Create and an Update.</remarks>
    public FilingParentFill PlanFor(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs) =>
        _judgment.Judge(row, context, refs);

    /// <summary>The tables a rule can copy from on a load, in ordinal order: the filing parents of the table, people and firms not.</summary>
    public IReadOnlyList<string> SourceTables => _judgment.SourceTables;

    /// <summary>Why a load fills <paramref name="column"/> from no rule of <paramref name="plan"/>, on any row: a
    /// <see cref="LoadedMappingReason"/>, a <see cref="FieldMappingReason"/> or the code of the refusal, as <see cref="PlanFor"/> gives it for
    /// a row; null when it may.</summary>
    /// <param name="column">The target column of a rule, in normal form.</param>
    /// <param name="plan">The found plan the rule is of.</param>
    public string? WhyNeverFilled(string column, MappingPlan plan)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(column);
        ArgumentNullException.ThrowIfNull(plan);
        return _judgment.WhyNeverFilled(column, plan);
    }
}
