using Spaarke.Dataverse.Invariants;

namespace Spaarke.Dataverse.Ip;

/// <summary>
/// spaarke-ip-module-r1: the registry form of the filing date rule (<see cref="IpInternationalFilingDate"/>), its derivation: a right on a phase
/// route that gives no filing date gets the one recorded on its PCT application, a validation or a unitary patent the one on its European patent. Fill-only: a date the row gives is left to
/// <see cref="IpInternationalFilingDateCheck"/>, and so is every row that could not be decided. A blank value is none given: the bulk writer
/// leaves it out of an update and never sends it as a clear.
/// </summary>
public sealed class IpInternationalFilingDateDerivation : IRowDerivation
{
    /// <summary>The registration name.</summary>
    public const string RegistrationName = "IP-international-filing-date";

    /// <summary>The one instance (stateless).</summary>
    public static IpInternationalFilingDateDerivation Instance { get; } = new();

    /// <inheritdoc />
    public string Name => RegistrationName;

    /// <inheritdoc />
    public IEnumerable<ReferenceFactRequest> FactsNeeded(InvariantRow row, InvariantWriteContext context) =>
        IpInternationalFilingDateRow.FactsFor(row);

    /// <inheritdoc />
    public DerivationResult Derive(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(refs);
        if (RowSupply.IsSupplied(row.GetMergedValue(IpBaseDateMap.FilingDateColumn))
            || IpInternationalFilingDateRow.Read(row, refs) is not { } read)
        {
            return DerivationResult.None;
        }

        var decision = IpInternationalFilingDate.Decide(read.Origin, read.Parent, namesFilingDate: false, filingDate: null, read.EntryDate);
        return decision is { Kind: IpFilingDateDecisionKind.Set, Date: { } date }
            ? DerivationResult.Propose(new Dictionary<string, object?>
            {
                // A registry row is an SDK row: a date-only column is its midnight, with no zone.
                [IpBaseDateMap.FilingDateColumn] = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified),
            })
            : DerivationResult.None;
    }
}

/// <summary>
/// spaarke-ip-module-r1: the registry form of the filing date rule (<see cref="IpInternationalFilingDate"/>), its check: the filing date of a right on
/// a phase route is the one recorded on its PCT application, or, with none recorded, a day before the entry date; that of a validation or a unitary
/// patent is the one recorded on its European patent, or, with none recorded, the one given. The codes are the BFF's. A
/// fact that was not loaded or not read refuses the row <see cref="IpRefusalCodes.CheckFailed"/>. A parent that does not exist keeps the
/// refusal of <see cref="IpClassificationCheck"/>, which runs before this. A create is always judged; an update only when it names the filing
/// type, the parent or one of the two dates.
/// </summary>
public sealed class IpInternationalFilingDateCheck : IRowCheck
{
    /// <summary>The registration name.</summary>
    public const string RegistrationName = "IP-international-filing-date-check";

    /// <summary>The one instance (stateless).</summary>
    public static IpInternationalFilingDateCheck Instance { get; } = new();

    /// <inheritdoc />
    public string Name => RegistrationName;

    /// <inheritdoc />
    public IEnumerable<ReferenceFactRequest> FactsNeeded(InvariantRow row, InvariantWriteContext context) =>
        IpInternationalFilingDateRow.FactsFor(row);

    /// <inheritdoc />
    public CheckResult Check(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(refs);
        if (!IpInternationalFilingDateRow.IsJudged(row))
            return CheckResult.Accept;
        if (IpInternationalFilingDateRow.Read(row, refs) is not { } read)
            return Undecided();

        // The derivation ran first, so a row that gave no date has the recorded one here.
        var decision = IpInternationalFilingDate.Decide(read.Origin, read.Parent, namesFilingDate: true, read.FilingDate, read.EntryDate);
        return decision.Kind switch
        {
            IpFilingDateDecisionKind.Admit => CheckResult.Accept,
            IpFilingDateDecisionKind.Refuse =>
                CheckResult.Reject(decision.Code!, IpBaseDateMap.FilingDateColumn, IpInternationalFilingDate.Detail(decision.Code!)),
            _ => Undecided(),
        };
    }

    private static CheckResult Undecided() => CheckResult.Reject(IpRefusalCodes.CheckFailed, IpBaseDateMap.FilingDateColumn,
        "The right's filing type, parent or dates could not be read, so its filing date could not be checked.");
}

/// <summary>What the two entries read of a row and its facts.</summary>
internal static class IpInternationalFilingDateRow
{
    /// <summary>The row's inputs to the decision.</summary>
    internal sealed record Input(IpFilingDateOrigin Origin, IpPctParent Parent, DateOnly? FilingDate, DateOnly? EntryDate);

    private static readonly string[] JudgedColumns =
        [IpNumbering.FilingTypeColumn, IpClassification.ParentColumn, .. IpBaseDateMap.BaseDateColumns];

    /// <summary>A right's create, or an update that names one of the rule's inputs.</summary>
    internal static bool IsJudged(InvariantRow row) =>
        string.Equals(row.Row.LogicalName, IpNumbering.RightTable, StringComparison.OrdinalIgnoreCase)
        && (row.Operation.Kind == InvariantOperationKind.Create || JudgedColumns.Any(row.Row.Attributes.ContainsKey));

    /// <summary>The filing type and the parent the row names.</summary>
    internal static IEnumerable<ReferenceFactRequest> FactsFor(InvariantRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (!IsJudged(row) || Id(row, IpNumbering.FilingTypeColumn) is not { } filingType)
            return [];

        var facts = new List<ReferenceFactRequest>(2) { IpRuleFacts.FilingType.For(filingType) };
        if (Id(row, IpClassification.ParentColumn) is { } parent)
            facts.Add(IpRuleFacts.ParentRight.For(parent));
        return facts;
    }

    /// <summary>The inputs, or <c>null</c> when the filing type, its route or a date of the row could not be read.</summary>
    internal static Input? Read(InvariantRow row, IReferenceSnapshot refs)
    {
        // A right with no filing type is on no route. One given without an id is IpLookupIdCheck's to refuse.
        if (!IsJudged(row) || Id(row, IpNumbering.FilingTypeColumn) is not { } filingTypeId)
            return new Input(IpFilingDateOrigin.Own, IpPctParent.None, null, null);
        if (!refs.Lookup(IpRuleFacts.FilingType, filingTypeId).TryGetValue(out var type) || type is not { State: IpReadState.Read, Value: { } filingType })
            return null;
        if (IpInternationalFilingDate.KnownOriginOf(filingType.Route) is not { } origin)
            return null;
        if (origin == IpFilingDateOrigin.Own)
            return new Input(origin, IpPctParent.None, null, null);
        if (!IpInternationalFilingDate.TryReadDate(row.GetMergedValue(IpBaseDateMap.FilingDateColumn), out var filed)
            || !IpInternationalFilingDate.TryReadDate(row.GetMergedValue(IpBaseDateMap.NationalPhaseEntryDateColumn), out var entered))
        {
            return null;
        }

        return new Input(origin, ParentOf(row, refs), filed, entered);
    }

    private static IpPctParent ParentOf(InvariantRow row, IReferenceSnapshot refs)
    {
        if (IpNumberingRowValues.SuppliedWithoutId(row, IpClassification.ParentColumn))
            return IpPctParent.Unreadable;
        if (Id(row, IpClassification.ParentColumn) is not { } parentId)
            return IpPctParent.None;
        return refs.Lookup(IpRuleFacts.ParentRight, parentId).TryGetValue(out var parent)
               && parent is { State: IpReadState.Read, Value: { FilingTypeCode.State: IpReadState.Read, FilingDate: { State: IpReadState.Read } date } facts }
            ? IpPctParent.Of(facts.FilingTypeCode.Value, date.Value?.Date)
            : IpPctParent.Unreadable;
    }

    private static Guid? Id(InvariantRow row, string column) => IpNumberingRowValues.Id(row.GetMergedValue(column));
}
