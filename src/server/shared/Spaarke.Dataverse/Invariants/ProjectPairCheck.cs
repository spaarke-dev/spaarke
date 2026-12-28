namespace Spaarke.Dataverse.Invariants;

/// <summary>
/// Contract row NEW-5 on the bulk path (spaarke-data-onboarding-r1 task 015 slice 4e): a load writes a project filed under nothing. A
/// project whose merged row names a regarding pair is refused; it is loaded without the pair, and the re-file pass files it.
/// </summary>
/// <remarks>
/// <para><b>Only an ordinary project gets here.</b> <see cref="SecureSinglePathCheck"/> asks about the project with its pair first, so
/// a Secure one goes to the Secure pass, and one whose owner is refused or undecided keeps that answer.</para>
/// <para>A stored half that was not read is undecided. Half a pair is not judged here: in the payload it is refused by
/// <see cref="TypeOnlyRegardingPairCheck"/>, and a stored id with no type leaves the owner undecided.</para>
/// </remarks>
public sealed class ProjectPairCheck : IRowCheck
{
    /// <summary>The invariant's name.</summary>
    public const string InvariantName = "ProjectLoadedUnfiled";

    /// <summary>Its position among the project's checks: directly after <see cref="SecureSinglePathCheck.Order"/>, so whether the project
    /// is Secure is told first, and after <see cref="UnchangedSinceLoadCheck.Order"/>, so a project a person filed is left as it
    /// is.</summary>
    public const int Order = 276;

    /// <summary>The project names a regarding pair.</summary>
    public const string RefileCode = "invariant.I-2.project_refile";

    /// <summary>The one table the rule is for.</summary>
    public const string TableName = "sprk_project";

    /// <inheritdoc />
    public string Name => InvariantName;

    /// <inheritdoc />
    public CheckResult Check(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs)
    {
        ArgumentNullException.ThrowIfNull(row);
        var handed = OwnerJudgment.AsHandedIn(row);
        var named = 0;
        var supplied = 0;
        foreach (var column in new[] { RecordColumnSets.RegardingPairTypeColumn, RecordColumnSets.RegardingPairIdColumn })
        {
            if (!InheritedAccessPermissionJudgment.TryMerge(handed, column, out var value))
            {
                return CheckResult.Reject(FilingNotMovedCheck.UndecidedCode, column,
                    $"Whether this project is filed under a record could not be told: the stored value of '{column}' was not read. It is not "
                    + "written; load the row again when it can be told.");
            }

            named += value is null ? 0 : 1;
            supplied += InheritedAccessPermissionJudgment.Supplies(handed, column) ? 1 : 0;
        }

        return named == 2
            ? CheckResult.Reject(RefileCode, RecordColumnSets.RegardingPairIdColumn,
                "A load writes a project filed under nothing. Load it without the regarding pair; the re-file pass files it afterwards.",
                isLasting: supplied == 2) // a stored half can change
            : CheckResult.Accept;
    }
}
