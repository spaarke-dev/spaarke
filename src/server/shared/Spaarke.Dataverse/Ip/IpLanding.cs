namespace Spaarke.Dataverse.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 029d (design-4043 §4 and §7, uac-r2 ruling 2026-12-10): onboarding's landing columns on the IP record
/// tables. The import writer sets them; no user request ever does (the BFF declares them writer-only on every IP table it creates,
/// <c>IpLandingColumnGuardTests</c>). They are evidence of where a row came from, never a permission: the one rule that reads them,
/// a right landing closed, keys on the <see cref="Invariants.InvariantPrincipal.Migration"/> principal first and reads them only then
/// (<see cref="IpStatusDerivation"/>).
/// </summary>
public static class IpLanding
{
    /// <summary>The row's import batch (lookup to <c>sprk_importbatch</c>; on the family and the right once DEF-1, #3938, adds it).</summary>
    public const string ImportBatchColumn = "sprk_importbatchid";

    /// <summary>The source system the row was imported from.</summary>
    public const string SourceSystemColumn = "sprk_sourcesystem";

    /// <summary>The row's id in the source system (with the system, the source alternate key).</summary>
    public const string SourceIdColumn = "sprk_sourceid";

    /// <summary>The source row's version when it was read.</summary>
    public const string SourceEtagColumn = "sprk_sourceetag";

    /// <summary>When the source row was read.</summary>
    public const string SourceAsOfColumn = "sprk_sourceasof";

    /// <summary>Every landing column.</summary>
    public static IReadOnlyList<string> Columns { get; } =
        [ImportBatchColumn, SourceSystemColumn, SourceIdColumn, SourceEtagColumn, SourceAsOfColumn];

    /// <summary>
    /// The IP record tables that carry the landing columns (tasks 012, 013, 014, 050, 060; notes/defer-issues.md DEF-1). Reference tables
    /// do not: they are seeded, never imported.
    /// </summary>
    public static IReadOnlyList<string> Tables { get; } =
    [
        IpNumbering.FamilyTable, IpNumbering.RightTable, IpLinks.LinkTable, "sprk_ipinventor", IpParties.InventorLinkTable,
        IpParties.OwnershipTable, "sprk_iptrademarkclass", "sprk_ipdesignitem", "sprk_iprenewal",
    ];
}
