using System.Collections.Frozen;
using Spaarke.Dataverse.Invariants;

namespace Spaarke.Dataverse.Ip;

/// <summary>
/// spaarke-ip-module-r1: a lookup an IP rule decides on must carry an id. A row that supplies one without an id (bound by alternate key,
/// an empty reference, an empty GUID) is undecided and refused <see cref="IpRefusalCodes.CheckFailed"/>, never accepted. It runs LAST on
/// its table, so a row another rule refuses keeps that rule's code. Reads no fact.
/// </summary>
/// <remarks>
/// <para><b>Which lookups.</b> <see cref="ColumnsByTable"/> lists the lookups whose id this check requires. The right's stage is required by
/// <see cref="IpStatusDerivation"/> and <see cref="IpBaseDateRequiredCheck"/> themselves, and a lookup a rule cannot do without (the
/// right's family, a link's from-right and type, a class row's or design item's right) by that rule. A new IP rule that reads a further
/// lookup adds it here unless it requires the id itself.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> (1) Existing: each rule reads its lookups through
/// <see cref="IpNumberingRowValues.Id"/>, which answers only "the id, or none". (2) Extension: one check per table states the requirement
/// once, where a refusal in each rule would repeat it. (3) Cost of doing nothing: the requirement that a rule decides on a supplied lookup
/// only by its id does not hold for a bulk row.</para>
/// </remarks>
public sealed class IpLookupIdCheck : IRowCheck
{
    /// <summary>The registration name.</summary>
    public const string RegistrationName = "IP-lookup-id";

    /// <summary>The one instance (stateless).</summary>
    public static IpLookupIdCheck Instance { get; } = new();

    private IpLookupIdCheck()
    {
    }

    /// <summary>The lookups this check requires an id of, by table (any case).</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> ColumnsByTable { get; } =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase)
        {
            [IpNumbering.RightTable] =
            [
                IpNumbering.FilingTypeColumn, IpNumbering.OfficeColumn, IpStatus.ClosedReasonColumn, IpClassification.ParentColumn,
            ],
            [IpLinks.LinkTable] = [IpLinks.ToRightColumn],
            [IpParties.InventorLinkTable] = [IpParties.FamilyColumn, IpParties.RightColumn],
            [IpParties.OwnershipTable] =
            [
                IpParties.FamilyColumn, IpParties.RightColumn, IpParties.OrganizationColumn, IpParties.ContactColumn,
            ],
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    /// <inheritdoc />
    public string Name => RegistrationName;

    /// <inheritdoc />
    public CheckResult Check(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (!ColumnsByTable.TryGetValue(row.Row.LogicalName, out var columns))
            return CheckResult.Accept;

        foreach (var column in columns)
        {
            if (IpNumberingRowValues.SuppliedWithoutId(row, column))
            {
                return CheckResult.Reject(IpRefusalCodes.CheckFailed, column,
                    $"The lookup {column} is given without an id, so the row could not be decided.");
            }
        }

        return CheckResult.Accept;
    }
}
