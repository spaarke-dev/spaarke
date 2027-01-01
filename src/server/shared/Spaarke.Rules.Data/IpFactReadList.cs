using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Spaarke.Dataverse.Ip.Reading;

namespace Spaarke.Rules.Data;

/// <summary>
/// Every table and column a run over the IP rights reads or finds rows by (task 414c), put together from the lists its readers use. A row's own id is not named: Dataverse gives
/// it with every row.
/// </summary>
/// <remarks>
/// <para><b>One list.</b> What the run proves (<see cref="IpFactReadProof"/>) and what its identity is given are this list. A test runs the readers and holds it to what they ask for.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> Existing: each reader's own list. Extension: they stay where they are; none of them knows the others.
/// Cost of doing nothing: the proof, the role and the field security would each name the columns again, and could each leave another one out.</para>
/// </remarks>
internal static class IpFactReadList
{
    /// <summary>When a Decision Record was created: <see cref="IpReinstatementReader"/> orders the records by it, besides <see cref="IpReinstatementRecord.Columns"/>.</summary>
    private const string CreatedOnColumn = "createdon";

    /// <summary>Table to columns, by logical name.</summary>
    internal static IReadOnlyDictionary<string, IReadOnlyList<string>> ByTable => new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
    {
        [IpRightParents.RightTable] = [.. OrdinaryIpRightChain.Columns.Union(IpFactRows.RightColumns).Union(IpFactRows.FilingDateParentColumns)],
        [IpNumbering.FamilyTable] = [.. IpRightParents.FamilyColumns.Union(IpFactRows.FamilyColumns)],
        [IpFactRows.LinkTable] = IpFactRows.LinkColumns,
        [IpFactRows.OfficeTable] = IpFactRows.OfficeColumns,
        [IpFactRows.StageTable] = IpFactRows.StageColumns,
        [IpFactRows.ClosedReasonTable] = IpFactRows.ClosedReasonColumns,
        [IpFactRows.LinkTypeTable] = IpFactRows.LinkTypeColumns,
        [IpFactRows.FilingTypeTable] = IpFactRows.FilingTypeColumns,
        [IpFactRows.ClassTable] = [IpClassDesign.RightColumn, .. IpFactRows.ClassColumns],
        [IpFactRows.DesignItemTable] = [IpClassDesign.RightColumn, .. IpFactRows.DesignItemColumns],
        [IpFactRows.OwnershipTable] = IpFactRows.OwnershipColumns,
        [IpRenewalRowIdCheck.Table] = [.. IpRenewalHistorySource.Columns.Union(IpFactRows.RenewalColumns)],
        [IpReinstatementRecord.Table] = [.. IpReinstatementRecord.Columns, CreatedOnColumn],
        [IpWizardRunRows.Table] = IpWizardRunRows.Columns,
        [RecordCreatorPersonColumn.TargetEntity] = [ApplicationUserRow.ApplicationIdAttribute],
        [IpSecureTeam.UnitTable] = IpSecureTeam.UnitColumns,
        [IpSecureTeam.TeamTable] = IpSecureTeam.TeamColumns,
        [RulesEventColumns.Table] = [.. RulesEventColumns.RestrictionColumns.Union(RulesEventColumns.FactColumns)],
        [RulesEventColumns.TypeTable] = RulesEventColumns.TypeColumns,
    };
}
