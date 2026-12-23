namespace Spaarke.Dataverse.Invariants;

/// <summary>
/// Contract row 7, invariant I-16, on the bulk path (spaarke-data-onboarding-r1 task 015 slice 4d-3): an event, a communication or a
/// document holds the Access Permission the records it is filed under give it. The rule is
/// <c>InheritedAccessPermissionJudgment</c>, on the row as every derivation left it.
/// </summary>
/// <remarks>
/// <para><b>Stated differences from the BFF.</b></para>
/// <list type="bullet">
/// <item>What cannot be told is refused. The BFF writes nothing and the reconcile job looks again.</item>
/// <item>An Update never writes the record, and writes the level only to raise a row that was filed under nothing and never narrowed
/// to Limited (<see cref="RaisedAccessPermission"/>). A raise to Restricted waits for the re-file pass
/// (<see cref="RestrictedRefileCode"/>). Any other stored level below what the new parents give is refused, and one at or above it
/// waits for the reconcile job. The BFF writes the new one.</item>
/// <item>A row is judged against its parents as stored before the chunk, so parents load first, in an earlier chunk.</item>
/// </list>
/// <para><b>Component justification (CLAUDE.md §11).</b> As the judgment's.</para>
/// </remarks>
public sealed class InheritedAccessPermissionCheck : IRowCheck
{
    /// <summary>The invariant's name (contract row 7, I-16), shared with <see cref="InheritedAccessPermissionDerivation"/>.</summary>
    public const string InvariantName = "InheritedAccessPermission";

    /// <summary>Its position among a table's checks: after the private message rule
    /// (<see cref="PrivateMessageNeverFiledCheck.Order"/>).</summary>
    public const int Order = 280;

    /// <summary>The row's level, or its access record, is not what the records it is filed under give it.</summary>
    public const string DiffersCode = "invariant.I-16.below_or_above_inherited";

    /// <summary>A record the row is filed under does not exist.</summary>
    public const string ParentNotFoundCode = "invariant.I-16.parent_not_found";

    /// <summary>The records a stored row is being filed under make it Restricted: the re-file pass takes it.</summary>
    public const string RestrictedRefileCode = "invariant.I-16.restricted_refile";

    /// <summary>What the row inherits could not be told.</summary>
    public const string UndecidedCode = "invariant.I-16.undecided";

    private readonly InheritedAccessPermissionJudgment _judgment;

    /// <summary>The check for <paramref name="table"/>.</summary>
    /// <param name="table">The table it is registered for: a key of <see cref="RecordFilingLookups.ByTable"/>.</param>
    /// <exception cref="ArgumentException">The rule does not apply to the table.</exception>
    public InheritedAccessPermissionCheck(string table) => _judgment = new InheritedAccessPermissionJudgment(table);

    /// <inheritdoc />
    public string Name => InvariantName;

    /// <inheritdoc />
    public IEnumerable<ReferenceFactRequest> FactsNeeded(InvariantRow row, InvariantWriteContext context) =>
        _judgment.FactsNeeded(row);

    /// <inheritdoc />
    public CheckResult Check(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs)
    {
        var outcome = _judgment.Judge(row, refs);
        return outcome.Result.IsAccepted && outcome.Derived.Count > 0
            ? CheckResult.Reject(UndecidedCode, outcome.Derived.Keys.First(),
                "The Access Permission this row inherits was not filled in, so it is not written.")
            : outcome.Result;
    }
}
