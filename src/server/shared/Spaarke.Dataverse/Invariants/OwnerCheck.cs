namespace Spaarke.Dataverse.Invariants;

/// <summary>
/// Contract row 5, invariant I-6, on the bulk path (spaarke-data-onboarding-r1 task 015 slice 4e): a new row belongs to the team the
/// BFF answered for it (<see cref="OwnerAnswer"/>), and a stored row whose empty filing is filled already does.
/// </summary>
/// <remarks>
/// <para><b>Create.</b> The bound <c>ownerid</c> is that team. When no lookup of the row decides its owner, it belongs to the team of
/// its mapped creator (<see cref="InvariantRow.MappedCreatorId"/>); a row that names nothing and has none is refused. A contact
/// needs no creator: it belongs to the customer's own team.</para>
/// <para><b>Update.</b> A load never changes an owner. Only one that fills an empty filing is compared, a lookup the stamp derivation
/// fills included.</para>
/// <para><b>The answer must be about this row:</b> decided over exactly the ownership parents of the derived row. A project with a
/// pair does not get here (<see cref="ProjectPairCheck"/>).</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> As the judgment's.</para>
/// </remarks>
public sealed class OwnerCheck : IRowCheck
{
    /// <summary>The invariant's name (contract row 5, I-6).</summary>
    public const string InvariantName = "OwnerAsAnswered";

    /// <summary>Its position among a table's checks: after the inherited Access Permission
    /// (<see cref="InheritedAccessPermissionCheck.Order"/>).</summary>
    public const int Order = 300;

    /// <summary>The bound owner is not the team the BFF answered.</summary>
    public const string MismatchCode = "invariant.I-6.owner_mismatch";

    /// <summary>The BFF refuses an owner for the row.</summary>
    public const string RefusedCode = "invariant.I-6.owner_refused";

    /// <summary>The row is filed under nothing and has no mapped creator.</summary>
    public const string NoSourceCode = "invariant.I-6.no_owner_source";

    /// <summary>Who owns the row could not be told.</summary>
    public const string UndecidedCode = "invariant.I-6.owner_undecided";

    /// <summary>Filing the stored row would give it another owner.</summary>
    public const string WouldChangeCode = "invariant.I-6.owner_would_change";

    private readonly OwnerJudgment _judgment;

    /// <summary>The check for <paramref name="table"/>, a key of <see cref="OwnershipLookups.ByTable"/>.</summary>
    /// <exception cref="ArgumentException">The table is no R1 table.</exception>
    public OwnerCheck(string table) => _judgment = new OwnerJudgment(table);

    /// <inheritdoc />
    public string Name => InvariantName;

    /// <inheritdoc />
    public IEnumerable<ReferenceFactRequest> FactsNeeded(InvariantRow row, InvariantWriteContext context)
    {
        ArgumentNullException.ThrowIfNull(row);
        return _judgment.AnswerNeeded(row);
    }

    /// <inheritdoc />
    public CheckResult Check(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(refs);
        var isNew = row.Operation.Kind == InvariantOperationKind.Create;
        if (!isNew && !FillsAnEmptyFiling(row))
        {
            return CheckResult.Accept;
        }

        if (_judgment.Ask(row, out var question) is { IsAccepted: false } fault)
        {
            return fault;
        }

        if (question is null)
        {
            return isNew
                ? CheckResult.Reject(NoSourceCode, OwnerJudgment.OwnerColumn,
                    $"This {_judgment.Table} is filed under nothing and names no creator, so nothing says who owns it. Map its legacy creator to "
                    + "a Spaarke user, or name the record it is filed under, and load the row again.")
                : _judgment.Undecided(OwnerJudgment.OwnerColumn, "the row names no record its owner can be decided from");
        }

        if (_judgment.Use(row, question, refs, out var answer) is { IsAccepted: false } unusable)
        {
            return unusable;
        }

        if (answer.State == OwnerAnswerState.Secure)
        {
            return _judgment.Secure(OwnerJudgment.OwnerColumn);
        }

        return isNew ? JudgeNew(row, answer.TeamId) : JudgeStored(row, answer.TeamId);
    }

    private CheckResult JudgeNew(InvariantRow row, Guid team) =>
        OwnerJudgment.TeamOf(row.Row.Attributes.TryGetValue(OwnerJudgment.OwnerColumn, out var bound) ? bound : null) == team
            ? CheckResult.Accept
            : CheckResult.Reject(MismatchCode, OwnerJudgment.OwnerColumn,
                $"The owner bound on this {_judgment.Table} is not the team Spaarke answered for it. Bind the answered team and load the row "
                + "again.");

    private CheckResult JudgeStored(InvariantRow row, Guid team)
    {
        var stored = row.Operation.ReadStored(OwnerJudgment.OwnerColumn);
        if (stored.State != StoredValueState.Known)
        {
            return _judgment.Undecided(OwnerJudgment.OwnerColumn, "its stored owner was not read");
        }

        return OwnerJudgment.TeamOf(stored.Value) == team
            ? CheckResult.Accept
            : CheckResult.Reject(WouldChangeCode, OwnerJudgment.OwnerColumn,
                $"Filing this {_judgment.Table} under the record it names would give it another owner, and a load changes no owner. The re-file "
                + "pass takes the row.");
    }

    /// <summary>Whether the derived payload names an ownership lookup or a pair half that is not known to be stored already.</summary>
    private bool FillsAnEmptyFiling(InvariantRow row) =>
        _judgment.FilingColumns.Any(column =>
            InheritedAccessPermissionJudgment.Supplies(row, column)
            && row.Operation.ReadStored(column).State != StoredValueState.Known);
}
