using Spaarke.Dataverse.Invariants;

namespace Spaarke.Dataverse.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 029b: the registry form of FR-09 (<see cref="IpFamilyRules"/>): a right names a family. Reads no fact.
/// </summary>
public sealed class IpFamilyRequiredCheck : IRowCheck
{
    /// <summary>The registration name.</summary>
    public const string RegistrationName = "IP-family-required";

    /// <summary>The one instance (stateless).</summary>
    public static IpFamilyRequiredCheck Instance { get; } = new();

    /// <inheritdoc />
    public string Name => RegistrationName;

    /// <inheritdoc />
    public CheckResult Check(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs)
    {
        ArgumentNullException.ThrowIfNull(row);
        return IpFamilyRules.Check(row.Row.LogicalName, IpNumberingRowValues.Id(row.GetMergedValue(IpFamilyRules.FamilyColumn))) is { } finding
            ? CheckResult.Reject(finding.Code, IpFamilyRules.FamilyColumn, finding.Detail)
            : CheckResult.Accept;
    }
}

/// <summary>
/// spaarke-ip-module-r1 task 029b: the registry form of FR-10 (<see cref="IpIdentityRules"/>). It proposes a right's identity columns.
/// A supplied identity column must equal the derived one (the BFF replaces a caller's value; a registry derivation is fill-only, so a
/// different supplied value is rejected <see cref="IpRefusalCodes.IdentityInvalid"/> rather than kept).
/// </summary>
public sealed class IpIdentityDerivation : IRowDerivation
{
    /// <summary>The registration name.</summary>
    public const string RegistrationName = "IP-identity";

    /// <summary>The one instance (stateless).</summary>
    public static IpIdentityDerivation Instance { get; } = new();

    /// <inheritdoc />
    public string Name => RegistrationName;

    /// <inheritdoc />
    public IEnumerable<ReferenceFactRequest> FactsNeeded(InvariantRow row, InvariantWriteContext context)
    {
        ArgumentNullException.ThrowIfNull(row);
        return IsRight(row) ? IpIdentityRules.FactsFor(RowOf(row)) : [];
    }

    /// <inheritdoc />
    public DerivationResult Derive(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(refs);
        if (!IsRight(row))
            return DerivationResult.None;

        switch (IpIdentityRules.Plan(RowOf(row), refs))
        {
            case IpRuleStep.Derived derived:
                {
                    var proposed = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                    foreach (var (column, value) in derived.Values.ToColumns())
                    {
                        var supplied = row.GetMergedValue(column);
                        if (RowSupply.IsSupplied(supplied))
                        {
                            if (!string.Equals(supplied as string, value as string, StringComparison.Ordinal))
                            {
                                return DerivationResult.Reject(IpRefusalCodes.IdentityInvalid, column,
                                    "The row's identity column differs from the one its numbers, office and filing type derive.");
                            }
                        }
                        else if (value is not null)
                        {
                            proposed[column] = value;
                        }
                    }

                    return proposed.Count == 0 ? DerivationResult.None : DerivationResult.Propose(proposed);
                }

            case IpRuleStep.Decided { Finding: { } finding }:
                return DerivationResult.Reject(finding.Code, null, finding.Detail);

            case IpRuleStep.Pending pending:
                return DerivationResult.Reject(IpRefusalCodes.IdentityUndecided, null,
                    $"The right's identity could not be derived: the fact '{pending.Facts[0].Kind.Name}' was not loaded.");

            default:
                return DerivationResult.Reject(IpRefusalCodes.IdentityUndecided, null, "The right's identity could not be derived.");
        }
    }

    private static bool IsRight(InvariantRow row) =>
        string.Equals(row.Row.LogicalName, IpNumbering.RightTable, StringComparison.OrdinalIgnoreCase);

    private static IpIdentityRow RowOf(InvariantRow row) => new(
        IpNumberingRowValues.Id(row.GetMergedValue(IpNumbering.FilingTypeColumn)),
        IpNumberingRowValues.Id(row.GetMergedValue(IpNumbering.OfficeColumn)),
        row.GetMergedValue(IpIdentityRules.ApplicationNumberColumn) as string,
        row.GetMergedValue(IpIdentityRules.InternationalNumberColumn) as string);
}

/// <summary>
/// spaarke-ip-module-r1 task 029b: the registry form of FR-08 (<see cref="IpClassification"/>). Task 029c: required links too, over
/// the right's existing links plus the links its batch stages (<see cref="IpClassificationScope.LinksFromFacts"/>).
/// </summary>
public sealed class IpClassificationCheck : IRowCheck
{
    /// <summary>The registration name.</summary>
    public const string RegistrationName = "IP-classification";

    /// <summary>The one instance (stateless).</summary>
    public static IpClassificationCheck Instance { get; } = new();

    /// <inheritdoc />
    public string Name => RegistrationName;

    /// <inheritdoc />
    public IEnumerable<ReferenceFactRequest> FactsNeeded(InvariantRow row, InvariantWriteContext context)
    {
        ArgumentNullException.ThrowIfNull(row);
        return IsRight(row) ? IpClassification.FactsFor(RowOf(row)) : [];
    }

    /// <inheritdoc />
    public CheckResult Check(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(refs);
        if (!IsRight(row))
            return CheckResult.Accept;

        return IpClassification.Plan(RowOf(row), refs) switch
        {
            IpRuleStep.Decided { Finding: null } => CheckResult.Accept,
            IpRuleStep.Decided { Finding: { } finding } => CheckResult.Reject(finding.Code, null, finding.Detail),
            IpRuleStep.Pending pending => CheckResult.Reject(IpRefusalCodes.ClassificationUndecided, null,
                $"The right's classification could not be decided: the fact '{pending.Facts[0].Kind.Name}' was not loaded."),
            _ => CheckResult.Reject(IpRefusalCodes.ClassificationUndecided, null, "The right's classification could not be decided."),
        };
    }

    private static bool IsRight(InvariantRow row) =>
        string.Equals(row.Row.LogicalName, IpNumbering.RightTable, StringComparison.OrdinalIgnoreCase);

    private static IpClassificationRow RowOf(InvariantRow row) => new(
        IpNumberingRowValues.Id(row.GetMergedValue(IpNumbering.FilingTypeColumn)),
        IpNumberingRowValues.Id(row.GetMergedValue(IpNumbering.OfficeColumn)),
        IpNumberingRowValues.WholeNumber(row.GetMergedValue(IpNumbering.IpTypeColumn)),
        IpNumberingRowValues.Id(row.GetMergedValue(IpClassification.ParentColumn)),
        IpNumberingRowValues.Id(row.GetMergedValue(IpClassification.StageColumn)),
        [.. IpClassification.FactColumns.Where(f => RowSupply.IsSupplied(row.GetMergedValue(f.Value))).Select(f => f.Key)],
        LinkTypeCodes: null,
        IpClassificationScope.LinksFromFacts,
        row.Row.Id == Guid.Empty ? row.Operation.StoredRow?.Id : row.Row.Id);
}
