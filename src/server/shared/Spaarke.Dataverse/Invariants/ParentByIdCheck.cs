namespace Spaarke.Dataverse.Invariants;

/// <summary>
/// Contract row 5 on the bulk path (spaarke-data-onboarding-r1 task 015 slice 4e): every lookup that decides who owns a row names a
/// record of its own table (<see cref="OwnershipLookups.ByTable"/>) by id alone. No owner is asked for a row
/// that does not (<c>OwnerJudgment.Ask</c>).
/// </summary>
/// <remarks>
/// <para><b>Why.</b> A reference that carries a key, an id beside it included, does not say which record the platform follows, so the
/// owner could be decided from one record and the row filed under another. The same holds for a reference to another table than the
/// lookup's, or to none.</para>
/// <para><b>What it judges.</b> The merged row as handed in. A stored lookup that was not read is undecided
/// (<see cref="OwnerCheck.UndecidedCode"/>). The regarding pair's type is judged by <see cref="TypeOnlyRegardingPairCheck"/>.</para>
/// </remarks>
public sealed class ParentByIdCheck : IRowCheck
{
    /// <summary>The invariant's name.</summary>
    public const string InvariantName = "OwnershipParentById";

    /// <summary>Its position among a table's checks: after row 1 (<see cref="ServerOwnedColumnsCheck.Order"/>).</summary>
    public const int Order = 205;

    /// <summary>A lookup that decides the owner is not a reference to a record of its table by id alone.</summary>
    public const string NotByIdCode = "invariant.I-6.parent_not_by_id";

    private readonly OwnerJudgment _judgment;

    /// <summary>The check for <paramref name="table"/>, a key of <see cref="OwnershipLookups.ByTable"/>.</summary>
    /// <exception cref="ArgumentException">The table is no R1 table, or has no ownership lookup.</exception>
    public ParentByIdCheck(string table)
    {
        _judgment = new OwnerJudgment(table);
        if (_judgment.Lookups.Count == 0)
        {
            throw new ArgumentException($"'{table}' has no lookup that decides its owner.", nameof(table));
        }
    }

    /// <inheritdoc />
    public string Name => InvariantName;

    /// <inheritdoc />
    public CheckResult Check(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs)
    {
        ArgumentNullException.ThrowIfNull(row);
        return _judgment.ReadParents(OwnerJudgment.AsHandedIn(row), out _);
    }
}
