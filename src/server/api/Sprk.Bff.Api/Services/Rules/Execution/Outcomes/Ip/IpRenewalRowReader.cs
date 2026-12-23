using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Spaarke.Rules;
using Sprk.Bff.Api.Services.Ip.Renewals;

namespace Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;

/// <summary>What <see cref="IpRenewalRowReader"/> found of one renewal period.</summary>
internal enum IpRenewalRowState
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

/// <summary>IP's own row of one renewal period. Every stored value is set only when <paramref name="State"/> is Found.</summary>
/// <param name="State">What was found.</param>
/// <param name="Outcome">The stored outcome (null: none yet).</param>
/// <param name="PaidOn">The stored paid date (null: none; IP stores none for a period paid by another channel).</param>
/// <param name="DecidedOn">The moment the stored decision was made (null: none).</param>
/// <param name="DueDate">The stored due date, as the engine planned it (null: none).</param>
/// <param name="OfficeZone">The office's time zone, as the engine resolved it from its release for the period and its Tasks (null: the row holds none, or one
/// that is not valid).</param>
/// <param name="OfficeZoneInvalid">Whether the row holds an office zone id that is not one the engine knows; false when it holds none.</param>
/// <param name="FaultType">The type of the read's fault, for the caller's log.</param>
internal readonly record struct IpRenewalRowRead(
    IpRenewalRowState State, long? Outcome = null, DateOnly? PaidOn = null, Instant? DecidedOn = null, DateOnly? DueDate = null, DateTimeZone? OfficeZone = null,
    bool OfficeZoneInvalid = false, string? FaultType = null);

/// <summary>
/// The engine's one read of IP's own renewal row of exactly one right and period (task 405b; uac-r2 items 3 and 6, 2026-12-22): how that period ended is
/// what its row says, never what the right's last paid or last recorded period says, because a later period can be paid while this one was abandoned.
/// </summary>
/// <remarks>
/// <para>Read app-only at the id the engine's own write gave the row. It counts only when this application created it for nobody, at that id, about this
/// right (<see cref="IpRenewalHistory.CountedPeriod"/>, W5's own check: a row whose outcome is not a known value is untrusted too). The one engine file that names W5 columns: the outcome, the paid date and the
/// decision time, read and never written (<c>IpRenewalW5ColumnGuardTests</c>); the office zone W3 stored likewise
/// (<c>IpRenewalOfficeZoneColumnGuardTests</c>). Its callers are pinned there too: the close and the RaiseRenewal handler, which use the outcome
/// only, and the completion intake.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: the close held this read as a private method. (2) Extension: it is that method,
/// moved here so that the intake judges a period by the same rules. (3) Cost of doing nothing: two copies of one trust check.</para>
/// </remarks>
internal static class IpRenewalRowReader
{
    /// <summary>The <see cref="IpRenewalRowRead.FaultType"/> of a read asked without this application's own id: no row could be trusted or refused.</summary>
    internal const string NoApplicationIdentity = "NoApplicationIdentity";

    /// <summary>Reads the row. Only the caller's own cancellation is thrown; any other fault is <see cref="IpRenewalRowState.Unreadable"/>.</summary>
    internal static async Task<IpRenewalRowRead> ReadAsync(IGenericEntityService dataverse, Guid rightId, int period, Guid app, CancellationToken ct)
    {
        if (app == Guid.Empty)
            return new IpRenewalRowRead(IpRenewalRowState.Unreadable, FaultType: NoApplicationIdentity);

        try
        {
            var query = new QueryExpression(IpRenewalPeriodWriter.Table)
            {
                ColumnSet = new ColumnSet(IpRenewalPeriodWriter.CreatedByColumn, IpRenewalPeriodWriter.CreatedOnBehalfByColumn,
                    IpRenewalPeriodWriter.RightColumn, IpRenewalPeriodWriter.DesignItemColumn, IpRenewalPeriodWriter.PeriodColumn, IpRenewalDecisionRules.OutcomeColumn,
                    IpRenewalDecisionRules.PaidOnColumn, IpRenewalDecisionRules.DecidedOnColumn, IpRenewalPeriodWriter.DueDateColumn,
                    IpRenewalPeriodWriter.OfficeZoneColumn),
                TopCount = 1,
            };
            query.Criteria.AddCondition(IpRenewalPeriodWriter.IdColumn, ConditionOperator.Equal, IpRenewalRowId.RowIdOf(rightId, designItemId: null, period));
            var answer = await dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)
                         ?? throw new InvalidOperationException("The renewal row read answered no result.");
            if (answer.Entities.FirstOrDefault() is not { } row)
                return new IpRenewalRowRead(IpRenewalRowState.Missing);

            var stored = new IpRenewalDecisionRow
            {
                Id = row.Id,
                CreatedBy = row.GetAttributeValue<EntityReference>(IpRenewalPeriodWriter.CreatedByColumn)?.Id,
                CreatedOnBehalfBy = row.GetAttributeValue<EntityReference>(IpRenewalPeriodWriter.CreatedOnBehalfByColumn)?.Id,
                RightId = row.GetAttributeValue<EntityReference>(IpRenewalPeriodWriter.RightColumn)?.Id,
                DesignItemId = row.GetAttributeValue<EntityReference>(IpRenewalPeriodWriter.DesignItemColumn)?.Id,
                PeriodNumber = row.GetAttributeValue<int?>(IpRenewalPeriodWriter.PeriodColumn),
                Outcome = row.GetAttributeValue<OptionSetValue>(IpRenewalDecisionRules.OutcomeColumn)?.Value,
            };
            if (stored.RightId != rightId || IpRenewalHistory.CountedPeriod(stored, app) != period)
                return new IpRenewalRowRead(IpRenewalRowState.Untrusted);

            var zoneId = row.GetAttributeValue<string>(IpRenewalPeriodWriter.OfficeZoneColumn);
            var zone = EngineEventColumns.ZoneIdProblem(zoneId) is null ? PinnedTimeZoneData.Zones.GetZoneOrNull(zoneId!) : null;
            return new IpRenewalRowRead(
                IpRenewalRowState.Found, row.GetAttributeValue<OptionSetValue>(IpRenewalDecisionRules.OutcomeColumn)?.Value,
                PaidOn: row.GetAttributeValue<DateTime?>(IpRenewalDecisionRules.PaidOnColumn) is { } paidOn ? DateOnly.FromDateTime(paidOn) : null,
                DecidedOn: row.GetAttributeValue<DateTime?>(IpRenewalDecisionRules.DecidedOnColumn) is { } decidedOn
                    ? Instant.FromDateTimeUtc(IpRenewalDecisionKey.ToStoredSecond(decidedOn)) : null,
                DueDate: row.GetAttributeValue<DateTime?>(IpRenewalPeriodWriter.DueDateColumn) is { } dueDate ? DateOnly.FromDateTime(dueDate) : null,
                OfficeZone: zone, OfficeZoneInvalid: zone is null && !string.IsNullOrEmpty(zoneId));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return new IpRenewalRowRead(IpRenewalRowState.Unreadable, FaultType: ex.GetType().Name);
        }
    }
}
