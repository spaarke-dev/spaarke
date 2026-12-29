namespace Spaarke.Dataverse.Invariants;

/// <summary>
/// Contract row 3, invariant I-3, on the bulk path (spaarke-data-onboarding-r1 task 015 slice 4d-4): a loaded event, communication or
/// document is written only when what its filing parent gives it could be told. The rule is <c>FieldMappingFromFilingParentJudgment</c>,
/// on the row as every derivation left it.
/// </summary>
/// <remarks>
/// <para><b>Stated difference from Repair.</b> Repair writes nothing when it cannot tell and is asked again; a load refuses the row. The
/// definite answers are the same: a row that gets nothing is accepted (<see cref="FilingParentFillState.Nothing"/>).</para>
/// <para><b>Last.</b> <see cref="Order"/> 320 is after the owner rules, so their codes are reported first.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> As the judgment's.</para>
/// </remarks>
public sealed class FieldMappingFromFilingParentCheck : IRowCheck
{
    /// <summary>The invariant's name (contract row 3, I-3), shared with <see cref="FieldMappingFromFilingParentDerivation"/>.</summary>
    public const string InvariantName = "FieldMappingFromFilingParent";

    /// <summary>Its position among a table's checks: after the owner's scope (<see cref="OwnerScopeCheck.Order"/>).</summary>
    public const int Order = 320;

    /// <summary>What the row gets from its filing parent could not be told.</summary>
    public const string UndecidedCode = "invariant.I-3.undecided";

    /// <summary>The filing parent is Secure while the owner answer says the row is not.</summary>
    public const string SourceSecureCode = "invariant.I-3.source_secure";

    /// <summary>The regarding pair names a kind of record nothing is filed under.</summary>
    public const string NonFilingSourceCode = "invariant.I-3.non_filing_source";

    private readonly FieldMappingFromFilingParentJudgment _judgment;

    /// <summary>The check for <paramref name="table"/>.</summary>
    /// <param name="table">The table it is registered for: a key of <see cref="RecordFilingLookups.ByTable"/>.</param>
    /// <exception cref="ArgumentException">The rule does not apply to the table.</exception>
    public FieldMappingFromFilingParentCheck(string table) => _judgment = new FieldMappingFromFilingParentJudgment(table);

    /// <inheritdoc />
    public string Name => InvariantName;

    /// <inheritdoc />
    public IEnumerable<ReferenceFactRequest> FactsNeeded(InvariantRow row, InvariantWriteContext context) =>
        _judgment.FactsNeeded(row);

    /// <inheritdoc />
    public CheckResult Check(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs)
    {
        var plan = _judgment.Judge(row, context, refs);
        if (CodeOf(plan.State) is { } code)
        {
            return CheckResult.Reject(code, plan.Column, plan.Explanation ?? "What this row gets from its filing parent could not be told.");
        }

        return plan.Fill.Count == 0
            ? CheckResult.Accept
            : CheckResult.Reject(UndecidedCode, plan.Fill.Keys.Order(StringComparer.Ordinal).First(),
                "A value this row gets from the record it is filed under was not filled in, so it is not written.");
    }

    /// <summary>The code a row is refused with for what its mapping came to; null when that refuses nothing.</summary>
    internal static string? CodeOf(FilingParentFillState state) => state switch
    {
        FilingParentFillState.Nothing or FilingParentFillState.Applied => null,
        FilingParentFillState.SourceSecure => SourceSecureCode,
        FilingParentFillState.NotAFilingSource => NonFilingSourceCode,
        _ => UndecidedCode,
    };
}
