using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Invariants;

namespace Spaarke.Dataverse.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 029d: the registry form of a right's status (<see cref="IpStatus.Plan"/>): the lifecycle and the ST.27
/// state and stage are derived from the stage (fill-only: a supplied value equal to the derived one is kept, a different one is
/// refused <see cref="IpRefusalCodes.LifecycleWrittenDirectly"/>), with the status rules (a close needs a closed reason, and so on).
/// </summary>
/// <remarks>
/// <para><b>Who may land a right closed.</b> A close is decided by the principal, and only then by the row:</para>
/// <list type="bullet">
/// <item><see cref="InvariantPrincipal.Migration"/> (the import, owner 2026-12-10; uac-r2 ruling, design-4043 §7 (a)): a right may
/// land closed, routine or non-routine, with no Decision Record, only when the row is its batch's own landed row (the import batch
/// column names the principal's batch, and the source system and source id are supplied) AND the batch is Released
/// (<see cref="IpRuleFacts.ImportBatch"/>). Otherwise <see cref="IpRefusalCodes.ImportCloseNotAllowed"/>.</item>
/// <item>A person, a system principal or an engine run: the BFF's rule (task 023 criterion 4). A routine close may be written; a
/// non-routine one is a Decision that only the typed stage change writes, so it is refused
/// <see cref="IpRefusalCodes.NonRoutineCloseNeedsStageChange"/>. Landing columns on such a row are never read.</item>
/// <item>Any other principal: undecided, never accepted (contract: a principal switch ends with a rejecting default).</item>
/// </list>
/// </remarks>
public sealed class IpStatusDerivation : IRowDerivation
{
    /// <summary>The registration name.</summary>
    public const string RegistrationName = "IP-status";

    /// <summary>The one instance (stateless).</summary>
    public static IpStatusDerivation Instance { get; } = new();

    /// <inheritdoc />
    public string Name => RegistrationName;

    /// <summary>Exactly the columns <see cref="Derive"/> proposes (<see cref="IpStatusValues.ToColumns"/>): the lifecycle and the two ST.27
    /// columns. All three are writer-only (<c>RecordTableRules.Ip</c>), so the registry accepts them from this derivation and from no
    /// other.</summary>
    public IReadOnlySet<string> DerivesServerOwnedColumns { get; } =
        System.Collections.Frozen.FrozenSet.ToFrozenSet(
            [IpStatus.LifecycleColumn, IpStatus.St27StateColumn, IpStatus.St27StageColumn], StringComparer.Ordinal);

    /// <inheritdoc />
    public IEnumerable<ReferenceFactRequest> FactsNeeded(InvariantRow row, InvariantWriteContext context)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(context);
        if (!IsRight(row))
            return [];

        var facts = new List<ReferenceFactRequest>(IpStatus.FactsFor(RowOf(row)));
        if (context.Principal is InvariantPrincipal.Migration migration)
            facts.Add(IpRuleFacts.ImportBatch.For(migration.BatchId));
        return facts;
    }

    /// <inheritdoc />
    public DerivationResult Derive(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(refs);
        if (!IsRight(row))
            return DerivationResult.None;

        if (IpNumberingRowValues.SuppliedWithoutId(row, IpClassification.StageColumn))
        {
            return DerivationResult.Reject(IpRefusalCodes.StatusUndecided, IpClassification.StageColumn,
                "The right's status could not be decided: its stage is given without an id.");
        }

        if (IpStatus.Plan(RowOf(row), refs) is not IpRuleStep.Status { Outcome: var outcome })
        {
            return DerivationResult.Reject(IpRefusalCodes.StatusUndecided, IpStatus.LifecycleColumn,
                "The right's status could not be decided: a fact it reads was not loaded.");
        }

        if (outcome.Finding is { } finding)
            return DerivationResult.Reject(finding.Code, null, finding.Detail);
        if (outcome.Derived is not { } derived)
            return DerivationResult.None;
        if (derived.IsClosed && CloseRefusal(row, context, refs, outcome) is { } refused)
            return refused;

        var proposed = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (column, value) in derived.ToColumns())
        {
            var supplied = row.GetMergedValue(column);
            if (RowSupply.IsSupplied(supplied))
            {
                if (IpNumberingRowValues.WholeNumber(supplied) != (long?)value)
                {
                    return DerivationResult.Reject(IpRefusalCodes.LifecycleWrittenDirectly, column,
                        "The right's status follows its stage and is never written directly; the row gives a different one.");
                }

                continue;
            }

            // A registry row is an SDK row: a choice is an OptionSetValue (task 029e review F2; the BFF's Web API path keeps the number).
            if (value is long number)
                proposed[column] = new OptionSetValue(checked((int)number));
        }

        return proposed.Count == 0 ? DerivationResult.None : DerivationResult.Propose(proposed);
    }

    /// <summary>The refusal of a close <paramref name="context"/>'s principal may not write on <paramref name="row"/>; <c>null</c> when it may.</summary>
    private static DerivationResult? CloseRefusal(
        InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs, IpStatusOutcome outcome)
    {
        switch (context.Principal)
        {
            case InvariantPrincipal.Migration migration:
                return ImportCloseRefusal(row, migration, refs);
            case InvariantPrincipal.Person or InvariantPrincipal.SystemPrincipal or InvariantPrincipal.EngineRun:
                return outcome.IsNonRoutineClose
                    ? DerivationResult.Reject(IpRefusalCodes.NonRoutineCloseNeedsStageChange, IpStatus.ClosedReasonColumn,
                        "A right cannot be written already closed for this reason, because the close must be recorded as a Decision: "
                        + "create the right open, then close it through the stage change, which records the Decision.")
                    : null;
            default:
                return DerivationResult.Reject(IpRefusalCodes.StatusUndecided, IpStatus.LifecycleColumn,
                    "The right's close could not be decided for this writer.");
        }
    }

    /// <summary>
    /// The import's closed-on-landing rule (design-4043 §7 (a)): the row is the batch's own landed row (all landing columns that
    /// identify it are supplied, and its batch is the principal's) and the batch is Released.
    /// </summary>
    private static DerivationResult? ImportCloseRefusal(InvariantRow row, InvariantPrincipal.Migration migration, IReferenceSnapshot refs)
    {
        var landed = IpNumberingRowValues.Id(row.GetMergedValue(IpLanding.ImportBatchColumn)) == migration.BatchId
                     && RowSupply.IsSupplied(row.GetMergedValue(IpLanding.SourceSystemColumn))
                     && RowSupply.IsSupplied(row.GetMergedValue(IpLanding.SourceIdColumn));
        if (!landed)
        {
            return DerivationResult.Reject(IpRefusalCodes.ImportCloseNotAllowed, IpStatus.LifecycleColumn,
                "An imported right lands closed only as its batch's own landed row: the import batch, source system and source id are required.");
        }

        var batch = refs.Lookup(IpRuleFacts.ImportBatch, migration.BatchId);
        if (!batch.IsLoaded)
        {
            return DerivationResult.Reject(IpRefusalCodes.StatusUndecided, IpStatus.LifecycleColumn,
                "The right's close could not be decided: the import batch's state was not loaded.");
        }

        return batch.TryGetValue(out var state) && state is { Released: true }
            ? null
            : DerivationResult.Reject(IpRefusalCodes.ImportCloseNotAllowed, IpStatus.LifecycleColumn,
                "An imported right lands closed only from a Released import batch.");
    }

    private static bool IsRight(InvariantRow row) =>
        string.Equals(row.Row.LogicalName, IpNumbering.RightTable, StringComparison.OrdinalIgnoreCase);

    /// <summary>The status input of <paramref name="row"/>: the lifecycle counts as named only when the payload names it.</summary>
    private static IpStatusRow RowOf(InvariantRow row)
    {
        var lifecycleNamed = row.Row.Attributes.ContainsKey(IpStatus.LifecycleColumn);
        return new IpStatusRow(
            IpNumberingRowValues.Id(row.GetMergedValue(IpClassification.StageColumn)),
            IpNumberingRowValues.Id(row.GetMergedValue(IpStatus.ClosedReasonColumn)),
            IpNumberingRowValues.WholeNumber(row.GetMergedValue(IpNumbering.IpTypeColumn)),
            lifecycleNamed,
            lifecycleNamed ? IpNumberingRowValues.WholeNumber(row.Row[IpStatus.LifecycleColumn]) : null);
    }
}
