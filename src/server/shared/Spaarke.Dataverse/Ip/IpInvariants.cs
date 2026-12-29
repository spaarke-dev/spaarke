using System.Collections.Frozen;
using Spaarke.Dataverse.Invariants;

namespace Spaarke.Dataverse.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 029 (DEF-24, #4043): the IP invariants in registry shape (contract §2.4), listed in
/// <c>RecordCreationService</c> pipeline order: per table, every derivation before every check (§2.3). Task 029a adds the numbering
/// pair; slices 029b to 029d add the family, identity, classification, link, party and status cores (029d's status derivation
/// carries the import's closed-on-landing rule); 029e registers the list in
/// onboarding's <c>IRecordInvariantRegistry</c>. <c>IpRuleCoreGuardTests</c> pins the order.
/// </summary>
public static class IpInvariants
{
    /// <summary>The entries, in pipeline order.</summary>
    public static IReadOnlyList<InvariantEntry> Entries { get; } =
    [
        new(IpNumbering.FamilyTable, 100, IpReferenceNumberDerivation.Instance),
        new(IpNumbering.FamilyTable, 100, IpNumberCollisionCheck.Instance),
        new(IpNumbering.RightTable, 100, IpReferenceNumberDerivation.Instance),
        new(IpNumbering.RightTable, 200, IpIdentityDerivation.Instance),
        new(IpNumbering.RightTable, 300, IpStatusDerivation.Instance),
        new(IpNumbering.RightTable, 400, IpInternationalFilingDateDerivation.Instance),
        new(IpNumbering.RightTable, 100, IpNumberCollisionCheck.Instance),
        new(IpNumbering.RightTable, 200, IpFamilyRequiredCheck.Instance),
        new(IpNumbering.RightTable, 300, IpClassificationCheck.Instance),
        new(IpNumbering.RightTable, 350, IpInternationalFilingDateCheck.Instance),
        new(IpNumbering.RightTable, 400, IpBaseDateRequiredCheck.Instance),
        new(IpNumbering.RightTable, 900, IpLookupIdCheck.Instance),
        new(IpLinks.LinkTable, 100, IpLinkDerivation.Instance),
        new(IpLinks.LinkTable, 100, IpLinkCheck.Instance),
        new(IpLinks.LinkTable, 900, IpLookupIdCheck.Instance),
        new(IpParties.InventorLinkTable, 100, IpPartyRowCheck.Instance),
        new(IpParties.InventorLinkTable, 200, IpInventorOrderCheck.Instance),
        new(IpParties.InventorLinkTable, 900, IpLookupIdCheck.Instance),
        new(IpParties.OwnershipTable, 100, IpPartyRowCheck.Instance),
        new(IpParties.OwnershipTable, 900, IpLookupIdCheck.Instance),
        new(IpClassDesign.ClassTable, 100, IpClassDesignCheck.Instance),
        new(IpClassDesign.DesignItemTable, 100, IpClassDesignCheck.Instance),
        new(IpRenewalRowIdCheck.Table, 100, IpRenewalRowIdCheck.Instance),
    ];
}

/// <summary>
/// spaarke-ip-module-r1 task 029a (design-4043 §9, uac-r2 ruling §10 C1): the ONLY columns onboarding's second-pass updater (its task
/// 070) may set on an IP row: the lookups that close the load-order cycles. Never <c>ownerid</c>, state, the family stamp or a
/// landing column. The updater is onboarding's; it pins its column set to this one. A test pins the set.
/// </summary>
public static class IpSecondPassColumns
{
    /// <summary>The allowed column of each table, by table (lower case).</summary>
    public static IReadOnlyDictionary<string, string> ByTable { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        [IpNumbering.FamilyTable] = "sprk_firstfilingrightid",
        [IpNumbering.RightTable] = "sprk_parentrightid",
    }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether the second pass may set <paramref name="column"/> on a row of <paramref name="table"/>.</summary>
    public static bool Allows(string? table, string? column) =>
        table is not null && column is not null
        && ByTable.TryGetValue(table, out var allowed)
        && string.Equals(allowed, column, StringComparison.OrdinalIgnoreCase);
}
