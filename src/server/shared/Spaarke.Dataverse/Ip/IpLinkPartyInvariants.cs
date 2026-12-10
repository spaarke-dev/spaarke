using Spaarke.Dataverse.Invariants;

namespace Spaarke.Dataverse.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 029c: the registry form of a link's derived column (<see cref="IpLinks.Plan"/>): the outside number's key
/// copy. The BFF replaces a caller's value; a registry derivation is fill-only, so a supplied value that differs is refused
/// <see cref="IpRefusalCodes.OutsideNumberInvalid"/> rather than kept. Reads no fact (the key copy depends on the number alone).
/// </summary>
public sealed class IpLinkDerivation : IRowDerivation
{
    /// <summary>The registration name.</summary>
    public const string RegistrationName = "IP-link-outside-number";

    /// <summary>The one instance (stateless).</summary>
    public static IpLinkDerivation Instance { get; } = new();

    /// <inheritdoc />
    public string Name => RegistrationName;

    /// <inheritdoc />
    public DerivationResult Derive(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (!string.Equals(row.Row.LogicalName, IpLinks.LinkTable, StringComparison.OrdinalIgnoreCase))
            return DerivationResult.None;

        var norm = IpNumberNormalizer.Normalise(row.GetMergedValue(IpLinks.OutsideNumberColumn) as string);
        var supplied = row.GetMergedValue(IpLinks.OutsideNumberNormColumn);
        if (RowSupply.IsSupplied(supplied))
        {
            return string.Equals(supplied as string, norm, StringComparison.Ordinal)
                ? DerivationResult.None
                : DerivationResult.Reject(IpRefusalCodes.OutsideNumberInvalid, IpLinks.OutsideNumberNormColumn,
                    "The link's outside number key copy does not match its outside number.");
        }

        return norm is null
            ? DerivationResult.None
            : DerivationResult.Propose(new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase) { [IpLinks.OutsideNumberNormColumn] = norm });
    }
}

/// <summary>
/// spaarke-ip-module-r1 task 029c: the registry form of the link rules (<see cref="IpLinks.Plan"/>): shape, then the link type applies
/// to the from-right's IP type. A from-right in the same batch is the host's to answer in <see cref="IpRuleFacts.RightIpType"/>.
/// </summary>
public sealed class IpLinkCheck : IRowCheck
{
    /// <summary>The registration name.</summary>
    public const string RegistrationName = "IP-link";

    /// <summary>The one instance (stateless).</summary>
    public static IpLinkCheck Instance { get; } = new();

    /// <inheritdoc />
    public string Name => RegistrationName;

    /// <inheritdoc />
    public IEnumerable<ReferenceFactRequest> FactsNeeded(InvariantRow row, InvariantWriteContext context)
    {
        ArgumentNullException.ThrowIfNull(row);
        return IsLink(row) ? IpLinks.FactsFor(RowOf(row)) : [];
    }

    /// <inheritdoc />
    public CheckResult Check(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(refs);
        if (!IsLink(row))
            return CheckResult.Accept;

        return IpLinks.Plan(RowOf(row), refs) switch
        {
            IpRuleStep.Add or IpRuleStep.Decided { Finding: null } => CheckResult.Accept,
            IpRuleStep.Decided { Finding: { } finding } => CheckResult.Reject(finding.Code, null, finding.Detail),
            IpRuleStep.Pending pending => CheckResult.Reject(IpRefusalCodes.LinkUndecided, null,
                $"The link could not be decided: the fact '{pending.Facts[0].Kind.Name}' was not loaded."),
            _ => CheckResult.Reject(IpRefusalCodes.LinkUndecided, null, "The link could not be decided."),
        };
    }

    private static bool IsLink(InvariantRow row) =>
        string.Equals(row.Row.LogicalName, IpLinks.LinkTable, StringComparison.OrdinalIgnoreCase);

    private static IpLinkRow RowOf(InvariantRow row) => new(
        IpNumberingRowValues.Id(row.GetMergedValue(IpLinks.FromRightColumn)),
        IpNumberingRowValues.Id(row.GetMergedValue(IpLinks.ToRightColumn)),
        IpNumberingRowValues.Id(row.GetMergedValue(IpLinks.LinkTypeColumn)),
        IpNumberingRowValues.Id(row.GetMergedValue(IpLinks.OutsideOfficeColumn)),
        row.GetMergedValue(IpLinks.OutsideNumberColumn) as string,
        row.GetMergedValue(IpLinks.OutsideDateColumn));
}

/// <summary>
/// spaarke-ip-module-r1 task 029c: the registry form of the party row rules (<see cref="IpParties.Refusal"/>) on inventor links and
/// ownership rows. Reads no fact.
/// </summary>
public sealed class IpPartyRowCheck : IRowCheck
{
    /// <summary>The registration name.</summary>
    public const string RegistrationName = "IP-party-row";

    /// <summary>The one instance (stateless).</summary>
    public static IpPartyRowCheck Instance { get; } = new();

    /// <inheritdoc />
    public string Name => RegistrationName;

    /// <inheritdoc />
    public CheckResult Check(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs)
    {
        ArgumentNullException.ThrowIfNull(row);
        var party = new IpPartyRow(row.Row.LogicalName,
            IpNumberingRowValues.Id(row.GetMergedValue(IpParties.FamilyColumn)),
            IpNumberingRowValues.Id(row.GetMergedValue(IpParties.RightColumn)),
            IpNumberingRowValues.Id(row.GetMergedValue(IpParties.OrganizationColumn)),
            IpNumberingRowValues.Id(row.GetMergedValue(IpParties.ContactColumn)),
            row.GetMergedValue(IpParties.ShareColumn),
            row.GetMergedValue(IpParties.FromDateColumn),
            row.GetMergedValue(IpParties.ToDateColumn));
        return IpParties.Refusal(party) is { } finding
            ? CheckResult.Reject(finding.Code, null, finding.Detail)
            : CheckResult.Accept;
    }
}

/// <summary>
/// spaarke-ip-module-r1 task 029c: the registry form of the inventor-order set rule (<see cref="IpParties.PlanOrder"/>): a link's order
/// is unique among the stored links of its right or family plus the links its batch stages there.
/// </summary>
public sealed class IpInventorOrderCheck : IRowCheck
{
    /// <summary>The registration name.</summary>
    public const string RegistrationName = "IP-inventor-order";

    /// <summary>The one instance (stateless).</summary>
    public static IpInventorOrderCheck Instance { get; } = new();

    /// <inheritdoc />
    public string Name => RegistrationName;

    /// <inheritdoc />
    public IEnumerable<ReferenceFactRequest> FactsNeeded(InvariantRow row, InvariantWriteContext context)
    {
        ArgumentNullException.ThrowIfNull(row);
        return LinkOf(row) is { Order: not null } link ? IpParties.OrderFactsFor(new IpPartyTarget(link.FamilyId, link.RightId)) : [];
    }

    /// <inheritdoc />
    public CheckResult Check(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(refs);
        if (LinkOf(row) is not { } link)
            return CheckResult.Accept;

        return IpParties.PlanOrder(link, refs) switch
        {
            IpRuleStep.Decided { Finding: null } => CheckResult.Accept,
            IpRuleStep.Decided { Finding: { } finding } => CheckResult.Reject(finding.Code, IpParties.OrderColumn, finding.Detail),
            IpRuleStep.Pending pending => CheckResult.Reject(IpRefusalCodes.PartyUndecided, IpParties.OrderColumn,
                $"The inventor order could not be checked: the fact '{pending.Facts[0].Kind.Name}' was not loaded."),
            _ => CheckResult.Reject(IpRefusalCodes.PartyUndecided, IpParties.OrderColumn, "The inventor order could not be checked."),
        };
    }

    /// <summary>The inventor link <paramref name="row"/> will be (its order as written; a value outside <c>int</c> is no order).</summary>
    private static IpInventorOrder? LinkOf(InvariantRow row)
    {
        if (!string.Equals(row.Row.LogicalName, IpParties.InventorLinkTable, StringComparison.OrdinalIgnoreCase))
            return null;

        var order = IpNumberingRowValues.WholeNumber(row.GetMergedValue(IpParties.OrderColumn));
        var id = row.Row.Id != Guid.Empty ? row.Row.Id : row.Operation.StoredRow?.Id ?? Guid.Empty;
        return new IpInventorOrder(id,
            IpNumberingRowValues.Id(row.GetMergedValue(IpParties.FamilyColumn)),
            IpNumberingRowValues.Id(row.GetMergedValue(IpParties.RightColumn)),
            order is >= int.MinValue and <= int.MaxValue ? (int)order : null);
    }
}
