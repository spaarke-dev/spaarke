using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Spaarke.Rules.Evaluation.Cycles;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;

namespace Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;

/// <summary>What <see cref="IpRenewalRowReader"/> found of one renewal period.</summary>
internal enum IpRenewalRowTrust
{
    /// <summary>The read faulted.</summary>
    Unreadable,

    /// <summary>No row at the id of this right and period.</summary>
    Missing,

    /// <summary>A row is there, but it is not this application's own row of this right and period.</summary>
    Untrusted,

    /// <summary>IP's own row of the period.</summary>
    Found,
}

/// <summary>What a renewal period's own row says about creating a Task of the period (task 405n; uac-r2 2026-12-22). A read that fails has no value here: it is thrown.</summary>
internal enum IpRenewalPeriodRowState
{
    /// <summary>No row at the id of this right and period: nobody has said anything about the period yet.</summary>
    NoRow,

    /// <summary>IP's own row, with no outcome or on hold.</summary>
    Open,

    /// <summary>IP's own row, finished: paid, paid by another channel, not payable, cancelled, abandoned by a person, or lapsed.</summary>
    Finished,

    /// <summary>IP's own row, abandoned under the client's standing instruction.</summary>
    StandingAbandoned,

    /// <summary>IP's own row, with an outcome this build does not know: neither finished nor open.</summary>
    UnknownOutcome,

    /// <summary>A row at the period's id that is not IP's own row of this right and period: it says nothing, so neither finished nor open.</summary>
    Untrusted,
}

/// <summary>IP's own row of one renewal period. The outcome and the paid date are set only when <paramref name="State"/> is Found.</summary>
/// <param name="State">What was found.</param>
/// <param name="Outcome">The stored outcome (null: none yet).</param>
/// <param name="PaidOn">The stored paid date (null: none; IP stores none for a period paid by another channel).</param>
/// <param name="FaultType">The type of the read's fault, for the caller's log.</param>
internal readonly record struct IpRenewalRowRead(IpRenewalRowTrust State, long? Outcome = null, DateOnly? PaidOn = null, string? FaultType = null);

/// <summary>
/// The engine's one read of IP's own renewal row of exactly one right and period (task 405b; uac-r2 items 3 and 6, 2026-12-22): how that period ended is
/// what its row says, never what the right's last paid or last recorded period says, because a later period can be paid while this one was abandoned.
/// </summary>
/// <remarks>
/// <para>Read app-only at the id the engine's own write gave the row. It counts only when this application created it for nobody, at that id, about this
/// right (<see cref="IpRenewalDecisionRules.TrustedPeriod"/>, W5's own check). The one engine file that names W5 columns: the outcome and the paid date, read
/// and never written (<c>IpRenewalW5ColumnGuardTests</c>). Its callers are pinned there too: the close, which uses the outcome only, and the completion
/// intake.</para>
/// <para><b>Task 405n.</b> <see cref="ReadRightAsync"/> gives every trusted row of the right, for the comparison before a renewal write
/// (<c>RenewalInputsReader</c>). To say which outcome a row holds and who decided it (<see cref="OutcomeOf"/>), it also reads the decision, its actor and the
/// pipeline: W5's columns, read and never written. <see cref="ReadPeriodStateAsync"/> reads one period's row last, just before a Task of it is created.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: the close held this read as a private method. (2) Extension: it is that method,
/// moved here so that the intake judges a period by the same rules. (3) Cost of doing nothing: two copies of one trust check.</para>
/// </remarks>
internal static class IpRenewalRowReader
{
    /// <summary>Reads the row. Only the caller's own cancellation is thrown; any other fault is <see cref="IpRenewalRowTrust.Unreadable"/>.</summary>
    internal static async Task<IpRenewalRowRead> ReadAsync(IGenericEntityService dataverse, Guid rightId, int period, Guid app, CancellationToken ct)
    {
        try
        {
            var query = new QueryExpression(IpRenewalPeriodWriter.Table)
            {
                ColumnSet = new ColumnSet(IpRenewalPeriodWriter.CreatedByColumn, IpRenewalPeriodWriter.CreatedOnBehalfByColumn,
                    IpRenewalPeriodWriter.RightColumn, IpRenewalPeriodWriter.DesignItemColumn, IpRenewalDecisionRules.OutcomeColumn,
                    IpRenewalDecisionRules.PaidOnColumn),
                TopCount = 1,
            };
            query.Criteria.AddCondition(IpRenewalPeriodWriter.IdColumn, ConditionOperator.Equal, IpRenewalRowId.RowIdOf(rightId, designItemId: null, period));
            var answer = await dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)
                         ?? throw new InvalidOperationException("The renewal row read answered no result.");
            if (answer.Entities.FirstOrDefault() is not { } row)
                return new IpRenewalRowRead(IpRenewalRowTrust.Missing);

            var stored = new IpRenewalDecisionRow
            {
                Id = row.Id,
                CreatedBy = row.GetAttributeValue<EntityReference>(IpRenewalPeriodWriter.CreatedByColumn)?.Id,
                CreatedOnBehalfBy = row.GetAttributeValue<EntityReference>(IpRenewalPeriodWriter.CreatedOnBehalfByColumn)?.Id,
                RightId = row.GetAttributeValue<EntityReference>(IpRenewalPeriodWriter.RightColumn)?.Id,
                DesignItemId = row.GetAttributeValue<EntityReference>(IpRenewalPeriodWriter.DesignItemColumn)?.Id,
            };
            if (stored.RightId != rightId || IpRenewalDecisionRules.TrustedPeriod(stored, app) != period)
                return new IpRenewalRowRead(IpRenewalRowTrust.Untrusted);

            return new IpRenewalRowRead(IpRenewalRowTrust.Found, row.GetAttributeValue<OptionSetValue>(IpRenewalDecisionRules.OutcomeColumn)?.Value,
                row.GetAttributeValue<DateTime?>(IpRenewalDecisionRules.PaidOnColumn) is { } paidOn ? DateOnly.FromDateTime(paidOn) : null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return new IpRenewalRowRead(IpRenewalRowTrust.Unreadable, FaultType: ex.GetType().Name);
        }
    }

    /// <summary>
    /// The trusted renewal rows of the right, active and inactive, each at the period its own id encodes (<see cref="IpRenewalHistory.Trusted"/>, the
    /// rule of IP's own facts). A fault is thrown, and so is an answer that is not whole.
    /// </summary>
    internal static async Task<IReadOnlyList<(int Period, IpRenewalDecisionRow Row)>> ReadRightAsync(
        IGenericEntityService dataverse, Guid rightId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dataverse);
        var query = new QueryExpression(IpRenewalPeriodWriter.Table) { ColumnSet = RowColumns() };
        query.Criteria.AddCondition(IpRenewalPeriodWriter.RightColumn, ConditionOperator.Equal, rightId);
        var answer = await dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)
                     ?? throw new InvalidOperationException("The renewal rows read answered no result.");
        if (answer.MoreRecords)
            throw new InvalidOperationException("The right has more renewal rows than one read returns.");

        var app = await dataverse.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        return IpRenewalHistory.Trusted(answer.Entities.Select(RowOf), rightId, designItemId: null, app);
    }

    /// <summary>
    /// What the period's own row says now, read by its id, for a Task about to be created (task 405n). By id and not by right, so a row at that id that is
    /// about another right is seen too. A fault is thrown, and so is an unknown application identity: neither is an answer.
    /// </summary>
    internal static async Task<IpRenewalPeriodRowState> ReadPeriodStateAsync(IGenericEntityService dataverse, Guid rightId, int period, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dataverse);
        var app = await dataverse.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        if (app == Guid.Empty)
            throw new InvalidOperationException("The application's identity could not be read.");

        var query = new QueryExpression(IpRenewalPeriodWriter.Table) { ColumnSet = RowColumns(), TopCount = 1 };
        query.Criteria.AddCondition(IpRenewalPeriodWriter.IdColumn, ConditionOperator.Equal, IpRenewalRowId.RowIdOf(rightId, designItemId: null, period));
        var answer = await dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)
                     ?? throw new InvalidOperationException("The renewal row read answered no result.");
        if (answer.Entities.FirstOrDefault() is not { } found)
            return IpRenewalPeriodRowState.NoRow;

        var row = RowOf(found);
        return row.RightId == rightId && IpRenewalDecisionRules.TrustedPeriod(row, app) == period ? StateOf(row) : IpRenewalPeriodRowState.Untrusted;
    }

    /// <summary>
    /// The outcome <paramref name="row"/> holds, for the renewal fingerprint; null for a value this build does not know. The two outcomes the period's own
    /// writer can cause have values of their own: "paid by another channel" with no decision and no paid date is the writer's own at create, and an
    /// abandonment whose decision is the standing instruction's is W5's. Read from the row alone: whether W5's record of it is intact is IP's to say,
    /// and W3 says it at every write, so this value never lets a do-not-pay record through by itself.
    /// </summary>
    internal static RenewalPeriodOutcome? OutcomeOf(IpRenewalDecisionRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return row.Outcome switch
        {
            IpFactCodes.OutcomePaid => RenewalPeriodOutcome.Paid,
            IpFactCodes.OutcomePaidOtherChannel => row is { Decision: null, PaidOn: null }
                ? RenewalPeriodOutcome.PaidOtherChannelAtCreation
                : RenewalPeriodOutcome.PaidOtherChannel,
            IpFactCodes.OutcomeAbandoned => HoldsStandingAbandon(row) ? RenewalPeriodOutcome.StandingAbandoned : RenewalPeriodOutcome.Abandoned,
            IpRenewalDecisionRules.OutcomeNotPayable => RenewalPeriodOutcome.NotPayable,
            IpRenewalDecisionRules.OutcomeCancelled => RenewalPeriodOutcome.Cancelled,
            null or IpFactCodes.OutcomeOnHold when row.Pipeline == IpRenewalDecisionRules.PipelineLapsed => RenewalPeriodOutcome.Lapsed,
            null or IpFactCodes.OutcomeOnHold when row is { Decision: IpRenewalDecisionRules.DecisionAbandon, DecisionActor: IpRenewalDecisionRules.ActorUser } =>
                RenewalPeriodOutcome.Abandoned,
            IpFactCodes.OutcomeOnHold => RenewalPeriodOutcome.OnHold,
            null => RenewalPeriodOutcome.NoOutcome,
            _ => null,
        };
    }

    /// <summary>
    /// What a TRUSTED row says of its period. Finished is IP's own <see cref="IpRenewalDecisionRules.IsSettled"/>, or any other known outcome than open or on
    /// hold. An abandonment under the standing instruction has a value of its own, and so has an outcome this build does not know, whatever else the row says.
    /// </summary>
    internal static IpRenewalPeriodRowState StateOf(IpRenewalDecisionRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (OutcomeOf(row) is null)
            return IpRenewalPeriodRowState.UnknownOutcome;
        if (IpRenewalDecisionRules.IsSettled(row, new IpRenewalRightStatus(Active: true, Lifecycle: null, ClosedReasonCode: null)))
            return IpRenewalPeriodRowState.Finished;
        if (HoldsStandingAbandon(row))
            return IpRenewalPeriodRowState.StandingAbandoned;
        return IpFactCodes.IsOpenOutcome(row.Outcome) ? IpRenewalPeriodRowState.Open : IpRenewalPeriodRowState.Finished;
    }

    private static bool HoldsStandingAbandon(IpRenewalDecisionRow row) => row is
    {
        Outcome: IpFactCodes.OutcomeAbandoned,
        Decision: IpRenewalDecisionRules.DecisionAbandon,
        DecisionActor: IpRenewalDecisionRules.ActorStanding,
    };

    /// <summary>The columns <see cref="RowOf"/> reads.</summary>
    private static ColumnSet RowColumns() => new ColumnSet(IpRenewalPeriodWriter.CreatedByColumn, IpRenewalPeriodWriter.CreatedOnBehalfByColumn,
        IpRenewalPeriodWriter.RightColumn, IpRenewalPeriodWriter.DesignItemColumn, IpRenewalPeriodWriter.PeriodColumn,
        IpRenewalPeriodWriter.PeriodsCoveredColumn, IpRenewalDecisionRules.OutcomeColumn, IpRenewalDecisionRules.PaidOnColumn,
        IpRenewalDecisionRules.DecisionColumn, IpRenewalDecisionRules.DecisionActorColumn, IpRenewalDecisionRules.PipelineColumn);

    private static IpRenewalDecisionRow RowOf(Entity row) => new()
    {
        Id = row.Id,
        CreatedBy = row.GetAttributeValue<EntityReference>(IpRenewalPeriodWriter.CreatedByColumn)?.Id,
        CreatedOnBehalfBy = row.GetAttributeValue<EntityReference>(IpRenewalPeriodWriter.CreatedOnBehalfByColumn)?.Id,
        RightId = row.GetAttributeValue<EntityReference>(IpRenewalPeriodWriter.RightColumn)?.Id,
        DesignItemId = row.GetAttributeValue<EntityReference>(IpRenewalPeriodWriter.DesignItemColumn)?.Id,
        PeriodNumber = row.GetAttributeValue<int?>(IpRenewalPeriodWriter.PeriodColumn),
        PeriodsCovered = row.GetAttributeValue<int?>(IpRenewalPeriodWriter.PeriodsCoveredColumn),
        Outcome = row.GetAttributeValue<OptionSetValue>(IpRenewalDecisionRules.OutcomeColumn)?.Value,
        PaidOn = row.GetAttributeValue<DateTime?>(IpRenewalDecisionRules.PaidOnColumn) is { } paidOn ? DateOnly.FromDateTime(paidOn) : null,
        Decision = row.GetAttributeValue<OptionSetValue>(IpRenewalDecisionRules.DecisionColumn)?.Value,
        DecisionActor = row.GetAttributeValue<OptionSetValue>(IpRenewalDecisionRules.DecisionActorColumn)?.Value,
        Pipeline = row.GetAttributeValue<OptionSetValue>(IpRenewalDecisionRules.PipelineColumn)?.Value,
    };
}
