namespace Spaarke.Dataverse.Invariants;

/// <summary>
/// Contract row 5 on the bulk path (spaarke-data-onboarding-r1 task 015 slice 4e): the owner of a row a load writes is a team in the
/// loading identity's own business unit or one below it, and in no reserved unit (Secure Record, direct messages, external
/// collaborators).
/// </summary>
/// <remarks>
/// On a Create the bound owner is judged, on an Update the stored one. An owner that is no team is out of scope. A scope that was not
/// loaded, or could not be told, is undecided.
/// </remarks>
public sealed class OwnerScopeCheck : IRowCheck
{
    /// <summary>The invariant's name.</summary>
    public const string InvariantName = "OwnerInScope";

    /// <summary>Its position among a table's checks: after the owner (<see cref="OwnerCheck.Order"/>).</summary>
    public const int Order = 310;

    /// <summary>The owner is no team this load may write for.</summary>
    public const string OutOfScopeCode = "invariant.owner_out_of_scope";

    /// <summary>Where the owner's team stands could not be told.</summary>
    public const string UndecidedCode = "invariant.owner_scope_undecided";

    /// <summary>The fact, by team id. A loader answers every team: one that does not exist is
    /// <see cref="OwnerTeamScope.Undetermined"/>.</summary>
    public static readonly ReferenceFactKind<Guid, OwnerTeamScope> TeamScope = new("OwnerTeamScope");

    private readonly OwnerJudgment _judgment;

    /// <summary>The check for <paramref name="table"/>, a key of <see cref="OwnershipLookups.ByTable"/>.</summary>
    /// <exception cref="ArgumentException">The table is no R1 table.</exception>
    public OwnerScopeCheck(string table) => _judgment = new OwnerJudgment(table);

    /// <inheritdoc />
    public string Name => InvariantName;

    /// <inheritdoc />
    public IEnumerable<ReferenceFactRequest> FactsNeeded(InvariantRow row, InvariantWriteContext context)
    {
        ArgumentNullException.ThrowIfNull(row);
        return ScopeNeeded(row);
    }

    /// <inheritdoc />
    public CheckResult Check(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(refs);
        var owner = OwnerOf(row);
        if (owner.State != StoredValueState.Known)
        {
            return Undecided("its owner was not read");
        }

        if (OwnerJudgment.TeamOf(owner.Value) is not { } team)
        {
            return OutOfScope("is no team");
        }

        return ScopeOf(team, refs) switch
        {
            OwnerTeamScope.InScope => CheckResult.Accept,
            OwnerTeamScope.OutOfScope => OutOfScope("is a team outside the business units this load writes to"),
            OwnerTeamScope.SecureRecord or OwnerTeamScope.ReservedOther => OutOfScope("is a team of a business unit Spaarke reserves"),
            _ => Undecided("the business unit of its owner's team could not be told"),
        };
    }

    /// <summary>The scope request for the team that owns <paramref name="row"/>; none when no team does.</summary>
    internal static IEnumerable<ReferenceFactRequest> ScopeNeeded(InvariantRow row) =>
        OwnerJudgment.TeamOf(OwnerOf(row).Value) is { } team ? [TeamScope.For(team)] : [];

    /// <summary>What was loaded for <paramref name="team"/>; undetermined when nothing was.</summary>
    internal static OwnerTeamScope ScopeOf(Guid team, IReferenceSnapshot refs) =>
        refs.Lookup(TeamScope, team).TryGetValue(out var scope) ? scope : OwnerTeamScope.Undetermined;

    /// <summary>The owner the row will have: the bound one on a Create, the stored one on an Update, which never sends one.</summary>
    private static StoredValue OwnerOf(InvariantRow row)
    {
        if (row.Operation.Kind == InvariantOperationKind.Update)
        {
            return row.Operation.ReadStored(OwnerJudgment.OwnerColumn);
        }

        return row.Row.Attributes.TryGetValue(OwnerJudgment.OwnerColumn, out var bound) && RowSupply.IsSupplied(bound)
            ? new StoredValue(StoredValueState.Known, bound)
            : new StoredValue(StoredValueState.Unread, null);
    }

    private CheckResult OutOfScope(string why) =>
        CheckResult.Reject(OutOfScopeCode, OwnerJudgment.OwnerColumn,
            $"The owner of this {_judgment.Table} {why}, so the load does not write it. Correct the record it is filed under or its mapped "
            + "creator, or have the row entered in Spaarke.");

    private CheckResult Undecided(string why) =>
        CheckResult.Reject(UndecidedCode, OwnerJudgment.OwnerColumn,
            $"Whether a load may write this {_judgment.Table} for its owner could not be told: {why}. It is not written; load the row again "
            + "when it can be told.");
}
