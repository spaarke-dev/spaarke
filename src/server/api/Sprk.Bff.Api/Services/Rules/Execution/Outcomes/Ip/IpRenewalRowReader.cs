using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Spaarke.Rules;
using Spaarke.Rules.Evaluation.Cycles;
using Sprk.Bff.Api.Services.Ip;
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

/// <summary>What a renewal period's own row says about creating a Task of the period (task 405n; uac-r2 2026-12-22). A read that fails has no value here: it is thrown.</summary>
internal enum IpRenewalPeriodRowState
{
    /// <summary>No row at the id of this right and period: nobody has said anything about the period yet.</summary>
    NoRow,

    /// <summary>IP's own row, with no outcome or on hold.</summary>
    Open,

    /// <summary>IP's own row, finished: paid, paid by another channel, not payable, abandoned by a person, lapsed, or not paid.</summary>
    Finished,

    /// <summary>
    /// IP's own row with the outcome Cancelled, not left behind by a reinstatement: finished, but it has no agreed meaning for the next period, so a
    /// person must look.
    /// </summary>
    Cancelled,

    /// <summary>IP's own row, abandoned under the client's standing instruction.</summary>
    StandingAbandoned,

    /// <summary>IP's own row, with an outcome this build does not know: neither finished nor open.</summary>
    UnknownOutcome,

    /// <summary>A row at the period's id that is not IP's own row of this right and period: it says nothing, so neither finished nor open.</summary>
    Untrusted,
}

/// <summary>
/// What the right's reinstatements leave of a period cannot be said now (task 405d): they cannot be read, or the period starts at or below their limit, covers
/// terms above it, and its row cannot be read. A type of its own, so that no caller takes it for "no row".
/// </summary>
internal sealed class IpReinstatementUnreadException : Exception
{
    public IpReinstatementUnreadException(Exception? cause = null)
        : base("What the right's reinstatements leave of the period cannot be read now.", cause)
    {
    }

    /// <summary>Whether <paramref name="fault"/> is this one, or was caused by it: the read of a right's facts gives it as the cause of its own fault.</summary>
    internal static bool IsCauseOf(Exception fault)
    {
        for (var each = fault; each is not null; each = each.InnerException)
        {
            if (each is IpReinstatementUnreadException)
                return true;
        }

        return false;
    }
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
    bool OfficeZoneInvalid = false, string? FaultType = null)
{
    /// <summary>Whether the row holds a rule key, which W3 stores when the engine raises the period (task 405ad). Any text counts; only an empty column is none.</summary>
    internal bool HasRuleKey { get; init; }
}

/// <summary>What a period's row says of the decision about the period, as the daily check compares it with today's standing instruction (task 405o).</summary>
internal enum IpRenewalRowDecision
{
    /// <summary>Nobody and no instruction decided it.</summary>
    None,

    /// <summary>A standing instruction decided to pay.</summary>
    Pay,

    /// <summary>A standing instruction decided not to renew.</summary>
    Abandon,

    /// <summary>A person decided it.</summary>
    ByPerson,

    /// <summary>It holds a decision that names nobody who made it, a decision or an actor that is none of those above, any decision beside a pipeline step that IP has no name for, an
    /// instruction's Pay of a period that is not open, or no decision beside an actor or a pipeline step that an undecided row does not have: nobody can say whose it is, or whether there is one.</summary>
    NotTold,
}

/// <summary>Why IP keeps the decision that an instruction made of a period, whatever today's instruction says (task 405o).</summary>
internal enum IpRenewalKept
{
    /// <summary>The series has a later period.</summary>
    LaterPeriod,

    /// <summary>A reinstatement of the right left the period behind.</summary>
    LeftBehind,

    /// <summary>The last day the period could be paid has passed.</summary>
    LapseDatePassed,

    /// <summary>Somebody acted on the decision to pay.</summary>
    PaymentUnderWay,

    /// <summary>The row holds the decision to pay and no payment step. IP takes that for a payment under way, and whether anybody acted on it can't be told.</summary>
    PaymentStepMissing,
}

/// <summary>One renewal row at a period's own id, as the daily check needs it (task 405l).</summary>
/// <param name="Id">The row's id.</param>
/// <param name="Period">The period the id encodes, whatever the row says.</param>
/// <param name="PeriodsCovered">How many periods it covers, as stored; null: not stored.</param>
/// <param name="Trusted">It is this application's own row of this right and period, by the check of every other reader here.</param>
/// <param name="Outcome">What it holds; null for a value this build does not know.</param>
/// <param name="DueDate">Its due date; null: none.</param>
internal readonly record struct IpRenewalPeriodRow(Guid Id, int Period, int? PeriodsCovered, bool Trusted, RenewalPeriodOutcome? Outcome, DateOnly? DueDate)
{
    /// <summary>The outcome column's own value; null: none. <see cref="Outcome"/> says an abandonment and a lapse of some rows that hold none.</summary>
    public long? StoredOutcome { get; init; }

    /// <summary>The rule the row was raised by; null when the column is empty. Any text counts as one, as for <see cref="IpRenewalRowRead.HasRuleKey"/>.</summary>
    public string? RuleKey { get; init; }

    /// <summary>That rule's version, as stored.</summary>
    public string? RuleVersion { get; init; }

    /// <summary>The row holds an office zone id, valid or not.</summary>
    public bool HasOfficeZone { get; init; }

    /// <summary>The row holds an office zone id that is not one the engine knows.</summary>
    public bool OfficeZoneInvalid { get; init; }

    /// <summary>What it says of the decision; null when nothing is asked of it: it is not trusted, its outcome is not known, or its decision is final for everybody
    /// (<see cref="IpRenewalDecisionRules.IsDecisionClosed"/>).</summary>
    public IpRenewalRowDecision? Decision { get; init; }

    /// <summary>Why IP keeps the instruction's decision it holds (<see cref="IpRenewalRowReader.WithKept"/>); null when it holds none, or one that IP would change.</summary>
    public IpRenewalKept? Kept { get; init; }

    /// <summary>The row as IP's rules take it, when it is trusted, stands abandoned and names a user as the one who decided; null otherwise. For
    /// <see cref="IpRenewalRowReader.ReadWithRecordAsync"/> only.</summary>
    internal IpRenewalDecisionRow? AbandonedByUser { get; init; }

    /// <summary>It holds an instruction's decision that IP keeps whatever today's instruction says.</summary>
    public bool IsKept => Kept is not null;
}

/// <summary>A right's renewal rows, from one read (task 405l; <see cref="IpRenewalRowReader.ReadForCheckAsync"/>).</summary>
/// <param name="Own">What <see cref="IpRenewalRowReader.ReadRightAsync"/> gives: the trusted rows, each at its period.</param>
/// <param name="AtPeriods">Every row at a period's own id of the right as a whole, trusted or not, by period.</param>
/// <param name="OfDesignItems">How many rows of the right are a design item's. They are in neither list.</param>
internal sealed record IpRenewalRightRows(
    IReadOnlyList<(int Period, IpRenewalDecisionRow Row)> Own, IReadOnlyList<IpRenewalPeriodRow> AtPeriods, int OfDesignItems);

/// <summary>
/// The engine's one read of IP's own renewal row of exactly one right and period (task 405b; uac-r2 items 3 and 6, 2026-12-22): how that period ended is
/// what its row says, never what the right's last paid or last recorded period says, because a later period can be paid while this one was abandoned.
/// </summary>
/// <remarks>
/// <para>Read app-only at the id the engine's own write gave the row, through the shared read of one row (<see cref="IpRenewalHistorySource.ReadRowAsync"/>). It counts only when this application created it on behalf of nobody, at that id, about this
/// right and period (<see cref="IpRenewalHistory.CountedPeriod"/>, W5's own check: a row whose outcome is not a known value is untrusted too). The one engine file that names W5 columns: the outcome, the paid date and the
/// decision time, and for task 405n those named below, read and never written (<c>IpRenewalW5ColumnGuardTests</c>); the office zone W3 stored likewise
/// (<c>IpRenewalOfficeZoneColumnGuardTests</c>). Its callers are pinned there too: the close and the RaiseRenewal handler, which use the outcome
/// only, the completion intake, and task 405n's renewal comparison and guard.</para>
/// <para><b>Task 405n.</b> <see cref="ReadRightAsync"/> gives every row of the right that is this application's own, for the comparison before a renewal write
/// (<c>RenewalInputsReader</c>), through the shared read of a right's rows (<see cref="IpRenewalHistorySource.ReadRowsAsync"/>). To say which outcome a row holds and who decided it (<see cref="OutcomeOf"/>), it also reads the decision, its actor and the
/// pipeline, and since task 405ad when it was decided and by whom: W5's columns, read and never written. <see cref="ReadPeriodStateAsync"/> reads one period's row last, just before a Task of it is created. Both keep
/// an outcome this build does not know apart from a row that is not this application's own (<see cref="OwnPeriodOf"/>).</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: the close held this read as a private method. (2) Extension: it is that method,
/// moved here so that the intake judges a period by the same rules. (3) Cost of doing nothing: two copies of one trust check.</para>
/// </remarks>
internal static class IpRenewalRowReader
{
    /// <summary>The <see cref="IpRenewalRowRead.FaultType"/> of a read asked without this application's own id: no row could be trusted or refused.</summary>
    internal const string NoApplicationIdentity = "NoApplicationIdentity";

    /// <summary>What the callers use of a trusted row; the columns that judge it come with <see cref="IpRenewalHistorySource.ReadRowAsync"/>.</summary>
    private static readonly IReadOnlyList<string> ValueColumns = new ColumnSet(
        IpRenewalDecisionRules.PaidOnColumn, IpRenewalDecisionRules.DecidedOnColumn, IpRenewalPeriodWriter.DueDateColumn, IpRenewalPeriodWriter.OfficeZoneColumn,
        IpRenewalPeriodWriter.RuleRefColumn).Columns;

    /// <summary>Reads the row. Only the caller's own cancellation is thrown; any other fault is <see cref="IpRenewalRowState.Unreadable"/>.</summary>
    internal static async Task<IpRenewalRowRead> ReadAsync(IGenericEntityService dataverse, Guid rightId, int period, Guid app, CancellationToken ct)
    {
        if (app == Guid.Empty)
            return new IpRenewalRowRead(IpRenewalRowState.Unreadable, FaultType: NoApplicationIdentity);

        try
        {
            if (await IpRenewalHistorySource.ReadRowAsync(dataverse, IpRenewalRowId.RowIdOf(rightId, designItemId: null, period), ValueColumns, ct)
                    .ConfigureAwait(false) is not { } row)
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
            var zone = ZoneOf(zoneId);
            return new IpRenewalRowRead(
                IpRenewalRowState.Found, row.GetAttributeValue<OptionSetValue>(IpRenewalDecisionRules.OutcomeColumn)?.Value,
                PaidOn: row.GetAttributeValue<DateTime?>(IpRenewalDecisionRules.PaidOnColumn) is { } paidOn ? DateOnly.FromDateTime(paidOn) : null,
                DecidedOn: row.GetAttributeValue<DateTime?>(IpRenewalDecisionRules.DecidedOnColumn) is { } decidedOn
                    ? Instant.FromDateTimeUtc(IpRenewalDecisionKey.ToStoredSecond(decidedOn)) : null,
                DueDate: row.GetAttributeValue<DateTime?>(IpRenewalPeriodWriter.DueDateColumn) is { } dueDate ? DateOnly.FromDateTime(dueDate) : null,
                OfficeZone: zone, OfficeZoneInvalid: zone is null && !string.IsNullOrEmpty(zoneId))
            {
                HasRuleKey = !string.IsNullOrEmpty(row.GetAttributeValue<string>(IpRenewalPeriodWriter.RuleRefColumn)),
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return new IpRenewalRowRead(IpRenewalRowState.Unreadable, FaultType: ex.GetType().Name);
        }
    }

    /// <summary>The zone a stored id names; null for none, and for one that is not valid.</summary>
    private static DateTimeZone? ZoneOf(string? zoneId) => EngineEventColumns.ZoneIdProblem(zoneId) is null ? PinnedTimeZoneData.Zones.GetZoneOrNull(zoneId!) : null;

    /// <summary>
    /// The renewal rows of the right that are this application's own, active and inactive, each at its period (<see cref="OwnPeriodOf"/>): those IP's own facts
    /// count, and those whose outcome this build does not know. A fault is thrown, and so are an answer that is not whole and an unknown application identity.
    /// </summary>
    internal static async Task<IReadOnlyList<(int Period, IpRenewalDecisionRow Row)>> ReadRightAsync(
        IGenericEntityService dataverse, Guid rightId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dataverse);
        var rows = await IpRenewalHistorySource.ReadRowsAsync(dataverse, [rightId], RowColumns, ct).ConfigureAwait(false);
        var app = await ApplicationIdAsync(dataverse, ct).ConfigureAwait(false);
        return rows.Select(RowOf).Select(r => (Period: OwnPeriodOf(r, rightId, app), Row: r))
            .Where(r => r.Period is not null).Select(r => (r.Period!.Value, r.Row)).ToList();
    }

    /// <summary>
    /// The right's renewal rows for the daily check, active and inactive, from one query (task 405l): the trusted ones as <see cref="ReadRightAsync"/> gives them, every row at a
    /// period's own id with its due date, its decision and whether it is trusted, whatever right it names now, and how many are a design item's. A fault is thrown, and so are an answer
    /// that is not whole and an unknown application identity.
    /// </summary>
    /// <remarks>
    /// Component justification (CLAUDE.md section 11). (1) Existing: <see cref="ReadRightAsync"/>, which leaves out the rows that are not trusted and gives no due date. (2) Extension: its
    /// callers count what it gives, so it stays as it is; this shares its query, its check and its reading of a row. (3) Cost of doing nothing: the check could not show a
    /// period's id that is taken, or a due date that differs.
    /// </remarks>
    internal static async Task<IpRenewalRightRows> ReadForCheckAsync(IGenericEntityService dataverse, Guid rightId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dataverse);
        var stored = await IpRenewalHistorySource.ReadRowsAsync(dataverse, [rightId], CheckColumns, ct).ConfigureAwait(false);
        var app = await ApplicationIdAsync(dataverse, ct).ConfigureAwait(false);
        var periods = IpRenewalPeriodRules.PeriodsById(rightId, designItemId: null);
        var own = new List<(int Period, IpRenewalDecisionRow Row)>();
        var atPeriods = new List<IpRenewalPeriodRow>();
        var ofDesignItems = 0;
        foreach (var entity in stored)
        {
            var zoneId = entity.GetAttributeValue<string>(IpRenewalPeriodWriter.OfficeZoneColumn);
            var row = RowOf(entity) with
            {
                DueDate = entity.GetAttributeValue<DateTime?>(IpRenewalPeriodWriter.DueDateColumn) is { } due ? DateOnly.FromDateTime(due) : null,
                GraceEnd = entity.GetAttributeValue<DateTime?>(IpRenewalPeriodWriter.GraceEndColumn) is { } grace ? DateOnly.FromDateTime(grace) : null,
                OfficeZoneId = zoneId,
                CreatedOn = entity.GetAttributeValue<DateTime?>(IpRenewalDecisionWriter.CreatedOnColumn),
            };
            var trusted = OwnPeriodOf(row, rightId, app);
            if (trusted is { } period)
                own.Add((period, row));
            if (periods.TryGetValue(row.Id, out var at))
            {
                atPeriods.Add(new IpRenewalPeriodRow(row.Id, at, row.PeriodsCovered, trusted == at, OutcomeOf(row), row.DueDate)
                {
                    Decision = trusted == at ? DecisionOf(row) : null,
                    AbandonedByUser = trusted == at && IpRenewalDecisionRules.IsAbandoned(row) && row.DecisionActor == IpRenewalDecisionRules.ActorUser ? row : null,
                    StoredOutcome = row.Outcome,
                    RuleKey = entity.GetAttributeValue<string>(IpRenewalPeriodWriter.RuleRefColumn) is { Length: > 0 } rule ? rule : null,
                    RuleVersion = entity.GetAttributeValue<string>(IpRenewalPeriodWriter.RuleVersionColumn),
                    HasOfficeZone = !string.IsNullOrEmpty(zoneId),
                    OfficeZoneInvalid = !string.IsNullOrEmpty(zoneId) && ZoneOf(zoneId) is null,
                });
            }
            else if (row.DesignItemId is not null)
            {
                ofDesignItems++;
            }
        }

        return new IpRenewalRightRows(own, [.. atPeriods.OrderBy(r => r.Period)], ofDesignItems);
    }

    /// <summary>
    /// <paramref name="rows"/>, each with whether and why IP keeps the decision an instruction made of its period (task 405o), by IP's own rules: a Pay of an open period whose payment is under way
    /// (<see cref="IpRenewalDecisionRules.PaymentStepOf"/>), and an Abandon that stays (<see cref="IpRenewalDecisionRules.AbandonStays"/>). Of several reasons a later period is named first, then
    /// a reinstatement: with either of them nobody can change the decision any more.
    /// </summary>
    /// <param name="rows">The right's rows, as <see cref="ReadForCheckAsync"/> gives them.</param>
    /// <param name="skippedThroughPeriod">The skip limit of the right's reinstatements; null when there is none.</param>
    /// <param name="now">The time of the check.</param>
    internal static IpRenewalRightRows WithKept(IpRenewalRightRows rows, int? skippedThroughPeriod, Instant now)
    {
        ArgumentNullException.ThrowIfNull(rows);
        return rows with { AtPeriods = [.. rows.AtPeriods.Select(r => r with { Kept = KeptBy(r) })] };

        IpRenewalKept? KeptBy(IpRenewalPeriodRow at)
        {
            if (at.Decision is not (IpRenewalRowDecision.Pay or IpRenewalRowDecision.Abandon))
                return null;
            var row = rows.Own.Single(o => o.Row.Id == at.Id).Row;
            var hasLater = IpRenewalDecisionRules.HasLaterPeriod(rows.Own, row.Id, at.Period);
            var stays = at.Decision == IpRenewalRowDecision.Pay
                ? IpRenewalDecisionRules.PaymentStepOf(row) is not null
                : IpRenewalDecisionRules.AbandonStays(row, now.ToDateTimeUtc(), hasLater, skippedThroughPeriod);
            return !stays ? null
                : hasLater ? IpRenewalKept.LaterPeriod
                : IpRenewalHistory.IsSkipped(row, skippedThroughPeriod) ? IpRenewalKept.LeftBehind
                : at.Decision == IpRenewalRowDecision.Abandon ? IpRenewalKept.LapseDatePassed
                : IpRenewalDecisionRules.PaymentStepOf(row) == IpRenewalDecisionKey.PaymentStepNotStated ? IpRenewalKept.PaymentStepMissing
                : IpRenewalKept.PaymentUnderWay;
        }
    }

    /// <summary>
    /// The periods of <paramref name="rows"/> that a person abandoned with a checked Decision Record of that very decision (task 405o): of the same row, by the same person and of the moment the row
    /// holds (<see cref="IpRenewalDecisionRules.HoldsRecord"/>, <see cref="IpRenewalDecisionRules.IsOfThisRow"/>). It is the record of a change of the decision: a close by hand never abandons
    /// (<see cref="IpRenewalDecisionKey.PersonCloseOutcomes"/>). A record that is not there, not trusted or of another decision is none. One query for all the right's records, and none without a row to ask for; a record is checked only when what it states is the row's decision.
    /// </summary>
    /// <remarks>Component justification (CLAUDE.md section 11). (1) Existing: <see cref="IpPeriodCloseRecords"/> reads and checks the records, and IP's rules say which one a row was written with. (2)
    /// Extension: nobody asks both for a row that is already written; this only joins them. (3) Cost of doing nothing: a period that a person abandoned for good stays a finding that nobody can settle.</remarks>
    /// <param name="dataverse">Reads as the application.</param>
    /// <param name="reinstatements">Gives the identities of the trust check.</param>
    /// <param name="rightId">The right.</param>
    /// <param name="rows">Its periods, as <see cref="ReadForCheckAsync"/> gave them.</param>
    /// <param name="ct">The caller's cancellation.</param>
    /// <exception cref="InvalidOperationException">The records, or an identity they are checked with, can't be read: nothing is known.</exception>
    internal static async Task<IReadOnlySet<int>> ReadWithRecordAsync(
        IGenericEntityService dataverse, IpReinstatementReader reinstatements, Guid rightId, IEnumerable<IpRenewalPeriodRow> rows, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dataverse);
        ArgumentNullException.ThrowIfNull(reinstatements);
        var found = new HashSet<int>();
        var asked = rows.Where(r => r.AbandonedByUser is { DecidedBy: not null }).ToList();
        if (asked.Count == 0)
            return found;

        var identities = reinstatements.NewIdentities();
        var writer = await identities.OntologyWriterAsync(ct).ConfigureAwait(false) ?? throw new InvalidOperationException("The record writer's identity is not known.");
        var records = await dataverse.RetrieveMultipleAsync(IpPeriodCloseRecords.QueryOf([rightId], writer), ct).ConfigureAwait(false);
        if (records is null || records.MoreRecords)
            throw new InvalidOperationException("The right's Decision Records were not read whole.");
        foreach (var at in asked)
        {
            var (row, person) = (at.AbandonedByUser!, at.AbandonedByUser!.DecidedBy!.Value);

            // Only the record of a change is compared, because a close by hand can't abandon a period: whoever lets it do so adds the close here.
            foreach (var record in records.Entities.Where(r => IpPeriodCloseRecords.StatedFactsOf(r) is IpDecisionChangeFacts { ChangedDecision: IpRenewalDecisionKey.Abandon } change
                         && change.RenewalId == row.Id && IpRenewalDecisionRules.HoldsRecord(row, change, person) && IpRenewalDecisionRules.IsOfThisRow(change.RowCreatedOn, row)))
            {
                switch (await IpPeriodCloseRecords.CheckAsync(record, rightId, identities, ct).ConfigureAwait(false))
                {
                    case IpPeriodRecordTrust.Trusted trusted when trusted.ConfirmedBy == person:
                        found.Add(at.Period);
                        break;
                    case IpPeriodRecordTrust.Unavailable unavailable:
                        throw new InvalidOperationException(unavailable.LogCode ?? "A Decision Record could not be checked.");
                }
            }
        }

        return found;
    }

    /// <summary>
    /// The pipeline steps that come before anybody decided: Unprocessed and Reminder sent. An undecided row has one of them or none. W3 (<see cref="IpRenewalPeriodWriter"/>) writes none when it makes the
    /// row, and a withdrawal empties the column. Any other step says that something was decided or done.
    /// </summary>
    private static readonly IReadOnlySet<long> StepsOfAnUndecidedRow = new HashSet<long> { IpRenewalDecisionRules.PipelineUnprocessed, IpRenewalDecisionRules.PipelineReminderSent };

    /// <summary>The row has no pipeline step, or one that IP has a name for.</summary>
    private static bool IsKnownStep(long? pipeline) => pipeline is null or (>= IpRenewalDecisionRules.PipelineUnprocessed and <= IpRenewalDecisionRules.PipelineLapsed);

    /// <summary>What <paramref name="row"/>, a trusted one, says of the decision about its period; null when nothing is asked of it (<see cref="IpRenewalPeriodRow.Decision"/>).</summary>
    private static IpRenewalRowDecision? DecisionOf(IpRenewalDecisionRow row)
    {
        if (OutcomeOf(row) is null || IpRenewalDecisionRules.IsDecisionClosed(row))
            return null;
        if (!IsKnownStep(row.Pipeline))
            return IpRenewalRowDecision.NotTold;
        if (IpRenewalDecisionRules.HoldsOpenStandingDecision(row))
        {
            return row.Decision == IpRenewalDecisionRules.DecisionAbandon ? IpRenewalRowDecision.Abandon
                : IpFactCodes.IsOpenOutcome(row.Outcome) ? IpRenewalRowDecision.Pay
                : IpRenewalRowDecision.NotTold;
        }

        return (row.Decision, row.DecisionActor) switch
        {
            (null or IpRenewalDecisionRules.DecisionUndecided, _) =>
                IpRenewalDecisionRules.IsAbandoned(row) ? IpRenewalRowDecision.ByPerson
                : row.DecisionActor is null or IpRenewalDecisionRules.ActorUser or IpRenewalDecisionRules.ActorStanding && (row.Pipeline is not { } step || StepsOfAnUndecidedRow.Contains(step))
                    ? IpRenewalRowDecision.None
                    : IpRenewalRowDecision.NotTold,
            (IpRenewalDecisionRules.DecisionPay or IpRenewalDecisionRules.DecisionAbandon or IpRenewalDecisionRules.DecisionHold, IpRenewalDecisionRules.ActorUser) =>
                IpRenewalRowDecision.ByPerson,
            _ => IpRenewalRowDecision.NotTold,
        };
    }

    /// <summary>
    /// What the period's own row says now, read by its id, for a Task about to be created (task 405n). By id and not by right, so a row at that id that is
    /// about another right is seen too. A fault is thrown, and so is an unknown application identity: neither is an answer. Task 405d: the right's
    /// reinstatements are read first of all and the row last. A reinstatement that is not trusted leaves the period unknown, whatever its row says, so the row is
    /// not read. For a period that starts at or below the limit the row still says more than the limit when it can be read (it may cover terms above it, or not be
    /// this application's own). When it cannot be read, the limit alone answers: finished, and never "no row"; but a period the plan extends above the limit is
    /// neither, and is asked again.
    /// </summary>
    /// <param name="dataverse">Reads as the application.</param>
    /// <param name="reinstatements">IP's reader of the right's reinstatements.</param>
    /// <param name="rightId">The right.</param>
    /// <param name="period">The period, by its first term.</param>
    /// <param name="throughPeriod">The last term it covers, where the caller's plan says it; else the period itself.</param>
    /// <param name="logger">The caller's log.</param>
    /// <param name="ct">The caller's cancellation.</param>
    /// <exception cref="IpReinstatementUnreadException">The reinstatements cannot be read, or the row of a period that ends above their limit cannot.</exception>
    internal static async Task<IpRenewalPeriodRowState> ReadPeriodStateAsync(
        IGenericEntityService dataverse, IpReinstatementReader reinstatements, Guid rightId, int period, int throughPeriod, ILogger logger, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dataverse);
        var reinstatement = await ReadReinstatementAsync(reinstatements, rightId, logger, ct).ConfigureAwait(false);
        if (reinstatement is IpLastingReinstatement.NotTrusted)
            return IpRenewalPeriodRowState.UnknownOutcome;

        var limit = reinstatement.SkippedThroughPeriod;
        try
        {
            return await ReadRowStateAsync(dataverse, rightId, period, limit, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsPeriodSkipped(period, period, limit) && (ex is not OperationCanceledException || !ct.IsCancellationRequested))
        {
            if (!IsPeriodSkipped(period, throughPeriod, limit))
                throw new IpReinstatementUnreadException(ex);
            logger.LogWarning("[RULES-RENEWAL] right {RightId}, period {Period}: the period's row could not be read ({ExceptionType}); the right's reinstatement leaves the period behind.",
                rightId, period, ex.GetType().Name);
            return IpRenewalPeriodRowState.Finished;
        }
    }

    private static async Task<IpRenewalPeriodRowState> ReadRowStateAsync(IGenericEntityService dataverse, Guid rightId, int period, int? limit, CancellationToken ct)
    {
        var app = await ApplicationIdAsync(dataverse, ct).ConfigureAwait(false);
        if (await IpRenewalHistorySource.ReadRowAsync(dataverse, IpRenewalRowId.RowIdOf(rightId, designItemId: null, period), RowColumns, ct)
                .ConfigureAwait(false) is not { } found)
            return StateWithoutRow(period, limit);

        var row = RowOf(found);
        return OwnPeriodOf(row, rightId, app) == period ? StateOf(row, limit) : IpRenewalPeriodRowState.Untrusted;
    }

    /// <summary>The right's lasting reinstatement, logged when it is not used (task 405d). One that is not available now is a fault, never "none".</summary>
    /// <exception cref="IpReinstatementUnreadException">It cannot be read now.</exception>
    internal static async Task<IpLastingReinstatement> ReadReinstatementAsync(
        IpReinstatementReader reinstatements, Guid rightId, ILogger logger, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(reinstatements);
        IpLastingReinstatement answer;
        try
        {
            answer = (await reinstatements.ReadAsync([rightId], reinstatements.NewIdentities(), IpReinstatementReader.EveryRecord, ct).ConfigureAwait(false))[rightId];
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            throw new IpReinstatementUnreadException(ex);
        }

        IpReinstatementReader.LogNotUsed(logger, rightId, answer);
        return answer is IpLastingReinstatement.Unavailable ? throw new IpReinstatementUnreadException() : answer;
    }

    /// <summary>
    /// The period of a row this application created on no one's behalf, at its own id, about <paramref name="rightId"/> as a whole; null for any other row. By
    /// IP's per-row check (<see cref="IpRenewalHistory.KindOf"/>), and not by <see cref="IpRenewalHistory.CountedPeriod"/>: a row whose outcome this build does
    /// not know keeps its period here, and <see cref="OutcomeOf"/> and <see cref="StateOf"/> then say that the outcome is not known.
    /// </summary>
    private static int? OwnPeriodOf(IpRenewalDecisionRow row, Guid rightId, Guid app) =>
        row.CreatedBy == app && row.RightId == rightId && row.DesignItemId is null
        && IpRenewalHistory.KindOf(row, app, NoOtherCreators) is IpRenewalRowKind.Counts or IpRenewalRowKind.UnknownOutcome
            ? row.PeriodNumber
            : null;

    /// <summary>The creators' kinds for <see cref="OwnPeriodOf"/>: it asks only about rows this application created, whose kind is not looked up.</summary>
    private static readonly IReadOnlyDictionary<Guid, IpRenewalCreatorKind> NoOtherCreators = new Dictionary<Guid, IpRenewalCreatorKind>();

    private static async Task<Guid> ApplicationIdAsync(IGenericEntityService dataverse, CancellationToken ct) =>
        await dataverse.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false) is var app && app != Guid.Empty
            ? app
            : throw new InvalidOperationException("The application's identity could not be read.");

    /// <summary>
    /// The outcome <paramref name="row"/> holds, for the renewal fingerprint; null for a value this build does not know. The two outcomes the period's own
    /// writer can cause have values of their own: "paid by another channel" with no decision, no paid date and neither the day nor the person of a decision is
    /// the writer's own at create, and an abandonment whose decision is the standing instruction's is W5's. With the day or the person of a decision, "paid by
    /// another channel" is a person's close of the period (task 405ad). Read from the row alone: whether W5's record of it is intact is IP's to say,
    /// and W3 says it at every write, so this value never lets a do-not-pay record through by itself.
    /// </summary>
    internal static RenewalPeriodOutcome? OutcomeOf(IpRenewalDecisionRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return row.Outcome switch
        {
            IpFactCodes.OutcomePaid => RenewalPeriodOutcome.Paid,
            IpFactCodes.OutcomePaidOtherChannel => row is { Decision: null, PaidOn: null, DecidedOn: null, DecidedBy: null }
                ? RenewalPeriodOutcome.PaidOtherChannelAtCreation
                : RenewalPeriodOutcome.PaidOtherChannel,
            IpFactCodes.OutcomeAbandoned => HoldsStandingAbandon(row) ? RenewalPeriodOutcome.StandingAbandoned : RenewalPeriodOutcome.Abandoned,
            IpRenewalDecisionRules.OutcomeNotPayable => RenewalPeriodOutcome.NotPayable,
            IpRenewalDecisionRules.OutcomeCancelled => RenewalPeriodOutcome.Cancelled,
            IpFactCodes.OutcomeNotPaid => RenewalPeriodOutcome.NotPaid,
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
    /// hold. An abandonment under the standing instruction has a value of its own, and so have the outcome Cancelled and an outcome this build does not know,
    /// whatever else the row says.
    /// A row that the right's reinstatements leave behind (<see cref="IpRenewalHistory.IsSkipped"/>) is finished, also when it is open.
    /// </summary>
    /// <param name="row">The row.</param>
    /// <param name="skippedThroughPeriod">The skip limit of the right's reinstatements, from the same read; null when there is none.</param>
    internal static IpRenewalPeriodRowState StateOf(IpRenewalDecisionRow row, int? skippedThroughPeriod)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (OutcomeOf(row) is null)
            return IpRenewalPeriodRowState.UnknownOutcome;
        if (IpRenewalHistory.IsSkipped(row, skippedThroughPeriod))
            return IpRenewalPeriodRowState.Finished;
        if (row.Outcome == IpRenewalDecisionRules.OutcomeCancelled)
            return IpRenewalPeriodRowState.Cancelled;
        if (IpRenewalDecisionRules.IsSettled(row, new IpRenewalRightStatus(Active: true, Lifecycle: null, ClosedReasonCode: null)))
            return IpRenewalPeriodRowState.Finished;
        if (HoldsStandingAbandon(row))
            return IpRenewalPeriodRowState.StandingAbandoned;
        return IpFactCodes.IsOpenOutcome(row.Outcome) ? IpRenewalPeriodRowState.Open : IpRenewalPeriodRowState.Finished;
    }

    /// <summary>What a period with no row is: W3 makes no new row at or below the skip limit, so such a period is finished.</summary>
    internal static IpRenewalPeriodRowState StateWithoutRow(int period, int? skippedThroughPeriod) =>
        IsPeriodSkipped(period, period, skippedThroughPeriod) ? IpRenewalPeriodRowState.Finished : IpRenewalPeriodRowState.NoRow;

    /// <summary><see cref="IpRenewalHistory.IsSkipped"/> for a period that a plan names, through the last period it covers, whether or not it has a row.</summary>
    internal static bool IsPeriodSkipped(int period, int throughPeriod, int? skippedThroughPeriod) =>
        IpRenewalHistory.IsSkipped(new IpRenewalDecisionRow { Id = Guid.Empty, PeriodNumber = period, PeriodsCovered = throughPeriod - period + 1 }, skippedThroughPeriod);

    private static bool HoldsStandingAbandon(IpRenewalDecisionRow row) => row is
    {
        Outcome: IpFactCodes.OutcomeAbandoned,
        Decision: IpRenewalDecisionRules.DecisionAbandon,
        DecisionActor: IpRenewalDecisionRules.ActorStanding,
    };

    /// <summary>The columns <see cref="RowOf"/> reads.</summary>
    private static readonly IReadOnlyList<string> RowColumns = new ColumnSet(IpRenewalPeriodWriter.CreatedByColumn, IpRenewalPeriodWriter.CreatedOnBehalfByColumn,
        IpRenewalPeriodWriter.RightColumn, IpRenewalPeriodWriter.DesignItemColumn, IpRenewalPeriodWriter.PeriodColumn,
        IpRenewalPeriodWriter.PeriodsCoveredColumn, IpRenewalDecisionRules.OutcomeColumn, IpRenewalDecisionRules.PaidOnColumn,
        IpRenewalDecisionRules.DecisionColumn, IpRenewalDecisionRules.DecisionActorColumn, IpRenewalDecisionRules.PipelineColumn,
        IpRenewalDecisionRules.DecidedOnColumn, IpRenewalDecisionRules.DecidedByColumn).Columns;

    /// <summary>The columns of <see cref="ReadForCheckAsync"/>: those of <see cref="RowOf"/>, the due date, the last day of grace, the rule and the office zone, who changed the row last and its version.</summary>
    private static readonly IReadOnlyList<string> CheckColumns = [.. RowColumns, .. new ColumnSet(IpRenewalPeriodWriter.DueDateColumn,
        IpRenewalPeriodWriter.GraceEndColumn, IpRenewalPeriodWriter.RuleRefColumn, IpRenewalPeriodWriter.RuleVersionColumn, IpRenewalPeriodWriter.OfficeZoneColumn, IpRenewalPeriodWriter.ModifiedByColumn, IpRenewalPeriodWriter.ModifiedOnBehalfByColumn, IpRenewalPeriodWriter.VersionColumn,
        IpRenewalDecisionWriter.CreatedOnColumn).Columns];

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
        DecidedOn = row.GetAttributeValue<DateTime?>(IpRenewalDecisionRules.DecidedOnColumn),
        DecidedBy = row.GetAttributeValue<EntityReference>(IpRenewalDecisionRules.DecidedByColumn)?.Id,
    };
}
