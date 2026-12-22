using Spaarke.Dataverse.Invariants;

namespace Spaarke.Dataverse.Ip;

/// <summary>
/// spaarke-ip-module-r1 (DEF-40; owner decision D-ON-25, 2026-12-21): the registry form of the BFF's base-date rule
/// (<c>IpBaseDateRule.CreateRule</c>, rule code <see cref="RuleCode"/>): a right in an ACTIVE stage (neither Planned nor Closed) needs a filing
/// type and THE base date its filing type's creating Action code names (<see cref="IpBaseDateMap"/>); the code
/// <see cref="IpBaseDateMap.NoActionSentinel"/> needs none. The bulk path (onboarding's import) runs only the registry, so without this entry an
/// import would write active rights the BFF refuses, and the engine would never docket them. An import refuses the row at validate and preview
/// and writes nothing of it; the rest of the batch goes ahead (D-ON-25: no warn preset).
/// </summary>
/// <remarks>
/// <para><b>Same verdict as the BFF.</b> One decision over one map: the active stage test is the BFF's (<see cref="IpStageFacts.Lifecycle"/> is
/// neither <see cref="IpStatus.PlannedLifecycle"/> nor <see cref="IpStatus.ClosedLifecycle"/>); no stage, a Planned stage or a Closed
/// stage is admitted unchanged; an active stage with no filing type is refused <see cref="IpRefusalCodes.FilingTypeRequired"/>; a missing matching
/// date is refused <see cref="IpRefusalCodes.BaseDateRequired"/> naming the column (the other date never counts); a filing type that cannot be
/// read, has no code, or has a code the map does not list is refused <see cref="IpRefusalCodes.CheckFailed"/> (fail closed, even with a date);
/// so is a stage supplied without an id (<see cref="IpNumberingRowValues.SuppliedWithoutId"/>). A
/// parity test runs the BFF rule and this check over one input matrix.</para>
/// <para><b>Which rows.</b> A create is always judged. An update is judged only when its payload names the stage, the filing type or a base date
/// (the rule's three inputs; the BFF's typed stage move, base-date clear and filing-type change each decide the same way on the row as it will
/// be), on the merged row; an update that names none of them cannot change the verdict and is admitted, so a stored right that was dateless
/// before is not refused for an unrelated edit.</para>
/// <para><b>The result names</b> (<see cref="CheckResult.Details"/>, ids and codes only, never a name, number or date): <see cref="RuleCodeKey"/>,
/// <see cref="StageIdKey"/> (the stage that made the right active), <see cref="FilingTypeIdKey"/>, <see cref="CreatingActionCodeKey"/> (when the
/// filing type has one) and <see cref="RequiredColumnKey"/> (when the code names a date); <see cref="CheckResult.Column"/> is the required column
/// of a missing date. An import fixes the row programmatically from them.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> (1) Existing: <c>IpBaseDateRule</c> (BFF-only). (2) Extension: the registry cannot call a
/// BFF type; the rule's decision moves to a shared map plus this entry, and the BFF rule reads the same map. The registry's result shape carried
/// a code, a column and a free-text reason only, so <see cref="CheckResult.Details"/> and <see cref="InvariantRowDecision.Details"/> are added
/// (additive, null by default) for the filing type id, the creating Action code and the stage id, which have no other slot and which an import
/// must read without parsing text. (3) Cost of doing nothing: imports write active rights with no base date, which the engine never dockets.</para>
/// <para>Pure: reads the row, the context and the snapshot only; stage and creating Action code are facts
/// (<see cref="IpRuleFacts.StageStatus"/>, <see cref="IpRuleFacts.FilingTypeCreatingAction"/>).</para>
/// </remarks>
public sealed class IpBaseDateRequiredCheck : IRowCheck
{
    /// <summary>The registration name.</summary>
    public const string RegistrationName = "IP-base-date-required";

    /// <summary>The BFF rule's name for the same rule (<c>IpBaseDateRule.CreateRule</c>): named in every refusal's details.</summary>
    public const string RuleCode = "IpActiveCreateBaseDate";

    /// <summary>Details key: the rule's code (<see cref="RuleCode"/>).</summary>
    public const string RuleCodeKey = "rule_code";

    /// <summary>Details key: the right's filing type id (not set when the right has none).</summary>
    public const string FilingTypeIdKey = "filing_type_id";

    /// <summary>Details key: the filing type's creating Action code (not set when it has none or could not be read).</summary>
    public const string CreatingActionCodeKey = "creating_action_code";

    /// <summary>Details key: the base-date column the creating Action code requires (set when the code names one).</summary>
    public const string RequiredColumnKey = "required_column";

    /// <summary>Details key: the id of the stage that made the right active.</summary>
    public const string StageIdKey = "stage_id";

    /// <summary>The one instance (stateless).</summary>
    public static IpBaseDateRequiredCheck Instance { get; } = new();

    /// <inheritdoc />
    public string Name => RegistrationName;

    /// <inheritdoc />
    public IEnumerable<ReferenceFactRequest> FactsNeeded(InvariantRow row, InvariantWriteContext context)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (!IsJudged(row) || StageOf(row) is not { } stage)
            return [];

        var facts = new List<ReferenceFactRequest>(2) { IpRuleFacts.StageStatus.For(stage) };
        if (FilingTypeOf(row) is { } filingType)
            facts.Add(IpRuleFacts.FilingTypeCreatingAction.For(filingType));
        return facts;
    }

    /// <inheritdoc />
    public CheckResult Check(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(refs);
        if (!IsJudged(row))
            return CheckResult.Accept;
        if (IpNumberingRowValues.SuppliedWithoutId(row, IpClassification.StageColumn))
            return Undecided(null, null, null, "The right's stage is given without an id, so its base date could not be checked.");
        if (StageOf(row) is not { } stageId)
            return CheckResult.Accept;

        // The stage as the status rule reads it (it ran first and admitted the row; a fact that is not there now is undecided, never active).
        var stageFact = refs.Lookup(IpRuleFacts.StageStatus, stageId);
        if (!stageFact.TryGetValue(out var stageRead) || stageRead is not { State: IpReadState.Read, Value: { } stage })
            return Undecided(stageId, null, null, "The right's stage could not be read, so its base date could not be checked.");

        // Planned (waits for its move out) and Closed (a dead right) need no date.
        if (stage.Lifecycle == IpStatus.PlannedLifecycle || stage.Lifecycle == IpStatus.ClosedLifecycle)
            return CheckResult.Accept;

        if (FilingTypeOf(row) is not { } filingTypeId)
        {
            return CheckResult.Reject(IpRefusalCodes.FilingTypeRequired, IpNumbering.FilingTypeColumn,
                "Set the filing type before creating the right in an active stage.", Named(stageId, null, null, null));
        }

        var codeFact = refs.Lookup(IpRuleFacts.FilingTypeCreatingAction, filingTypeId);
        if (!codeFact.TryGetValue(out var codeRead) || codeRead is not { State: IpReadState.Read, Value: { } creatingAction })
            return Undecided(stageId, filingTypeId, null, "The right's filing type could not be read, so its base date could not be checked.");

        var mapping = IpBaseDateMap.Resolve(creatingAction.Code);
        switch (mapping.Kind)
        {
            case IpBaseDateMapKind.Exempt:
                return CheckResult.Accept;

            case IpBaseDateMapKind.Column:
                return RowSupply.IsSupplied(row.GetMergedValue(mapping.Column!))
                    ? CheckResult.Accept
                    : CheckResult.Reject(IpRefusalCodes.BaseDateRequired, mapping.Column,
                        "Set the base date its filing type's creating Action runs from before creating the right in an active stage.",
                        Named(stageId, filingTypeId, creatingAction.Code!.Trim(), mapping.Column));

            case IpBaseDateMapKind.Unknown:
                return Undecided(stageId, filingTypeId, creatingAction.Code!.Trim(), "The right's filing type names a creating Action code that has no known base date.");

            default:
                return Undecided(stageId, filingTypeId, null, "The right's filing type has no creating Action code, so its base date could not be checked.");
        }
    }

    private static CheckResult Undecided(Guid? stageId, Guid? filingTypeId, string? creatingActionCode, string reason) =>
        CheckResult.Reject(IpRefusalCodes.CheckFailed, null, reason, Named(stageId, filingTypeId, creatingActionCode, null));

    private static Dictionary<string, string> Named(Guid? stageId, Guid? filingTypeId, string? creatingActionCode, string? requiredColumn)
    {
        var details = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [RuleCodeKey] = RuleCode,
        };
        if (stageId is { } stage)
            details[StageIdKey] = stage.ToString("D");
        if (filingTypeId is { } id)
            details[FilingTypeIdKey] = id.ToString("D");
        if (creatingActionCode is not null)
            details[CreatingActionCodeKey] = creatingActionCode;
        if (requiredColumn is not null)
            details[RequiredColumnKey] = requiredColumn;
        return details;
    }

    /// <summary>A right's create; or an update whose payload names the stage, the filing type or a base date.</summary>
    private static bool IsJudged(InvariantRow row)
    {
        if (!string.Equals(row.Row.LogicalName, IpNumbering.RightTable, StringComparison.OrdinalIgnoreCase))
            return false;

        return row.Operation.Kind == InvariantOperationKind.Create
               || row.Row.Attributes.ContainsKey(IpClassification.StageColumn)
               || row.Row.Attributes.ContainsKey(IpNumbering.FilingTypeColumn)
               || IpBaseDateMap.BaseDateColumns.Any(row.Row.Attributes.ContainsKey);
    }

    private static Guid? StageOf(InvariantRow row) => IpNumberingRowValues.Id(row.GetMergedValue(IpClassification.StageColumn));

    private static Guid? FilingTypeOf(InvariantRow row) => IpNumberingRowValues.Id(row.GetMergedValue(IpNumbering.FilingTypeColumn));
}
