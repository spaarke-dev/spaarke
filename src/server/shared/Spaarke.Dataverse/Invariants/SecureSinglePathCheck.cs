namespace Spaarke.Dataverse.Invariants;

/// <summary>
/// Contract row 6 on the bulk path (spaarke-data-onboarding-r1 task 015 slice 4e): a load writes no Secure row, on Create or on Update.
/// Such a row goes through Spaarke in the Secure pass, which gives it the Secure owner.
/// </summary>
/// <remarks>
/// <para><b>Secure is any of:</b> the answer to the owner question says so (a record the row names, or one above it, is); the row's own
/// flag says so, on a table that has one; or the stored row is owned in the Secure Record unit.</para>
/// <para><b>The flag.</b> A supplied one that is anything but an explicit no counts as Secure, and so does a stored one, an empty one
/// included, as the BFF reads it.</para>
/// <para><b>Never ordinary by default.</b> A flag, owner, unit or answer that was not read is undecided. On an Update the question is
/// asked whenever the merged row names a parent or a pair, also when the load does not touch the filing.</para>
/// </remarks>
public sealed class SecureSinglePathCheck : IRowCheck
{
    /// <summary>The invariant's name.</summary>
    public const string InvariantName = "SecureSinglePath";

    /// <summary>Its position among a table's checks: after the private message rule
    /// (<see cref="PrivateMessageNeverFiledCheck.Order"/>) and before the inherited Access Permission
    /// (<see cref="InheritedAccessPermissionCheck.Order"/>) and the project's pair (<see cref="ProjectPairCheck.Order"/>), so a Secure
    /// row goes to the Secure pass, not to the re-file pass.</summary>
    public const int Order = 275;

    /// <summary>The row is Secure.</summary>
    public const string SecureCode = "invariant.I-2.secure_single_path";

    private const string SecureFlag = "sprk_issecure";

    private readonly OwnerJudgment _judgment;
    private readonly bool _holdsFlag;

    /// <summary>The check for <paramref name="table"/>, a key of <see cref="OwnershipLookups.ByTable"/>.</summary>
    /// <exception cref="ArgumentException">The table is no R1 table.</exception>
    public SecureSinglePathCheck(string table)
    {
        _judgment = new OwnerJudgment(table);
        _holdsFlag = RecordColumnSets.R1SecureRootTables.Contains(_judgment.Table);
    }

    /// <inheritdoc />
    public string Name => InvariantName;

    /// <inheritdoc />
    public IEnumerable<ReferenceFactRequest> FactsNeeded(InvariantRow row, InvariantWriteContext context)
    {
        ArgumentNullException.ThrowIfNull(row);
        return _judgment.AnswerNeeded(row).Concat(
            row.Operation.Kind == InvariantOperationKind.Update ? OwnerScopeCheck.ScopeNeeded(row) : []);
    }

    /// <inheritdoc />
    public CheckResult Check(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(refs);
        return OwnerJudgment.DefiniteFirst(SecureCode, [Flag(row), StoredOwner(row, refs), Answer(row, refs)]);
    }

    private CheckResult Flag(InvariantRow row)
    {
        if (!_holdsFlag)
        {
            return CheckResult.Accept;
        }

        if (InheritedAccessPermissionJudgment.Supplies(row, SecureFlag) && row.Row[SecureFlag] is not false)
        {
            return _judgment.Secure(SecureFlag);
        }

        if (row.Operation.Kind == InvariantOperationKind.Create)
        {
            return CheckResult.Accept;
        }

        var stored = row.Operation.ReadStored(SecureFlag);
        return stored.State == StoredValueState.Unread
            ? _judgment.SecureUndecided(SecureFlag, $"the stored value of '{SecureFlag}' was not read")
            : stored.Value is false ? CheckResult.Accept : _judgment.Secure(SecureFlag);
    }

    private CheckResult StoredOwner(InvariantRow row, IReferenceSnapshot refs)
    {
        if (row.Operation.Kind == InvariantOperationKind.Create)
        {
            return CheckResult.Accept;
        }

        var stored = row.Operation.ReadStored(OwnerJudgment.OwnerColumn);
        if (stored.State != StoredValueState.Known)
        {
            return _judgment.SecureUndecided(OwnerJudgment.OwnerColumn, "its stored owner was not read");
        }

        // An owner that is no team is in no unit of its own; OwnerScopeCheck refuses it.
        return OwnerJudgment.TeamOf(stored.Value) is not { } team
            ? CheckResult.Accept
            : OwnerScopeCheck.ScopeOf(team, refs) switch
            {
                OwnerTeamScope.SecureRecord => _judgment.Secure(OwnerJudgment.OwnerColumn),
                OwnerTeamScope.InScope or OwnerTeamScope.OutOfScope or OwnerTeamScope.ReservedOther => CheckResult.Accept,
                _ => _judgment.SecureUndecided(OwnerJudgment.OwnerColumn, "the business unit of its stored owner could not be told"),
            };
    }

    private CheckResult Answer(InvariantRow row, IReferenceSnapshot refs)
    {
        if (_judgment.Ask(row, out var question) is { IsAccepted: false } fault)
        {
            return fault;
        }

        if (question is null)
        {
            return CheckResult.Accept;
        }

        var used = _judgment.Use(row, question, refs, out var answer);
        return used.IsAccepted && answer.State == OwnerAnswerState.Secure ? _judgment.Secure(OwnerJudgment.OwnerColumn) : used;
    }
}
