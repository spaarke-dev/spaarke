namespace Spaarke.Dataverse.Onboarding;

/// <summary>
/// The <c>sprk_importbatch</c> columns that decide whether a batch may load, grouped by who may write them (uac-r2 DEF-45, task 049).
/// The one list in code; <c>scripts/dataverse/Setup-OnboardingBatchSecurity.ps1</c> field-secures exactly these columns.
/// </summary>
/// <remarks>
/// <para>Enforced by: <c>ImportBatchSecuredColumnsGuardTests</c> (these lists equal the script's, and hold every column
/// <see cref="ImportBatchStateMachine.ApprovedFieldsMatch"/> compares or the store holds against the approval's Decision Record). Of the
/// person lookups only the two the security script creates are here; the schema script secures the others.</para>
/// <para>Component justification (CLAUDE.md §11): Existing: the column names on <see cref="ImportBatchStore"/>, reused here. Extension:
/// the store's own lists say which move writes a column, not who may write it. Cost of doing nothing: the script and the tests would each
/// keep their own list, and a compared column could stay unsecured without a failing test.</para>
/// </remarks>
public static class ImportBatchSecuredColumns
{
    /// <summary>What was approved, and the approval itself, then the policy request. Only the BFF writes them; the migration identity
    /// reads them. <c>sprk_triggerpolicyrequest</c> is one of them for its own reason: it must have the same single writer as
    /// <c>sprk_triggerpolicyrequestedby</c>, which names its author and whom four-eyes bars. <see cref="ImportBatchStateMachine.ApprovedFieldsMatch"/>
    /// does not compare it, and starting a stage does not clear it.</summary>
    public static IReadOnlyList<string> Approval { get; } =
    [
        ImportBatchStore.ApprovalColumn, ImportBatchStore.ApprovedMappingVersionColumn, ImportBatchStore.ApprovedReportHashColumn,
        ImportBatchStore.TriggerPolicyHashColumn, ImportBatchStore.TriggerPolicyRequestColumn,
    ];

    /// <summary>The batch's status and what validation wrote. The BFF and the migration identity write them, so none of them alone
    /// proves an approval. <c>sprk_statuschangedon</c> is one of them because the approval check reads it: it names the validation cycle the
    /// approval's Decision Record must state.</summary>
    public static IReadOnlyList<string> Shared { get; } =
    [
        ImportBatchStore.StatusColumn, ImportBatchStore.ReportHashColumn, ImportBatchStore.MappingVersionColumn,
        ImportBatchStore.TriggerPolicyColumn, ImportBatchStore.StatusChangedOnColumn,
    ];

    /// <summary>The identity that loads the batch. Only the BFF writes it; the migration identity reads it.</summary>
    public const string LoadedBy = ImportBatchStore.LoadedByColumn;

    /// <summary>The fallback team as chosen, who chose or cleared it, and the team as approved. Only the BFF writes them; the migration
    /// identity reads them.</summary>
    public static IReadOnlyList<string> FallbackTeam { get; } =
        [ImportBatchStore.FallbackTeamColumn, ImportBatchStore.FallbackTeamByColumn, ImportBatchStore.ApprovedFallbackTeamColumn];

    /// <summary>Every column above.</summary>
    public static IReadOnlyList<string> All { get; } = [.. Approval, .. Shared, LoadedBy, .. FallbackTeam];
}
