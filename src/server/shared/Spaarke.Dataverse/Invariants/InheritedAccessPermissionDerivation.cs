using System.Collections.Frozen;

namespace Spaarke.Dataverse.Invariants;

/// <summary>
/// The derivation of contract row 7, invariant I-16 (spaarke-data-onboarding-r1 task 015 slice 4d-3): it fills the Access Permission
/// of a new event, communication or document from the records it is filed under, and on the last two the access record beside it. On
/// an Update it only raises the level of a row that was filed under nothing (<see cref="RaisedAccessPermission"/>).
/// </summary>
/// <remarks>
/// <para><b>Values only.</b> The rule is <c>InheritedAccessPermissionJudgment</c>. This proposes values only when the judgment
/// accepts the row, and never rejects: <see cref="InheritedAccessPermissionCheck"/> refuses it, after the earlier rows.</para>
/// <para><b>After the stamp.</b> <see cref="Order"/> 280 is after <see cref="CoreAncestorStampDerivation.Order"/>, so the lookups
/// that derivation fills are read as the row's own.</para>
/// <para><b>The one writer.</b> It declares both columns (<see cref="DerivesServerOwnedColumns"/>), and
/// <see cref="RecordColumnSupply"/> names it as the only derivation that may set them. It is not registered for a matter or a
/// project, whose Access Permission is not inherited on this path.</para>
/// </remarks>
public sealed class InheritedAccessPermissionDerivation : IRowDerivation
{
    /// <summary>Its position among a table's derivations.</summary>
    public const int Order = InheritedAccessPermissionCheck.Order;

    private readonly InheritedAccessPermissionJudgment _judgment;

    /// <summary>The derivation for <paramref name="table"/>.</summary>
    /// <param name="table">The table it is registered for: a key of <see cref="RecordFilingLookups.ByTable"/>.</param>
    /// <exception cref="ArgumentException">The rule does not apply to the table.</exception>
    public InheritedAccessPermissionDerivation(string table)
    {
        _judgment = new InheritedAccessPermissionJudgment(table);
        DerivesServerOwnedColumns = _judgment.DerivedColumns.ToFrozenSet(StringComparer.Ordinal);
    }

    /// <inheritdoc />
    public string Name => InheritedAccessPermissionCheck.InvariantName;

    /// <inheritdoc />
    public IReadOnlySet<string> DerivesServerOwnedColumns { get; }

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
