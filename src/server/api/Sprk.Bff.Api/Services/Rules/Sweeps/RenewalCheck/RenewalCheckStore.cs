using System.Globalization;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using NodaTime;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Notifications;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Column = Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck.RenewalCheckColumns;

namespace Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;

/// <summary>
/// spaarke-rules-engine-r1 task 405l: the one reader and writer of <c>sprk_renewalcheck</c> (docs/data-model/sprk_renewalcheck.md), a writer-only table.
/// Ids, codes, dates and counts only (ADR-015).
/// </summary>
/// <remarks>
/// <para><b>Trust.</b> A row is used only when this application created it and last modified it (<see cref="RunRecorder.IntegrityOf"/>) and it is at
/// the id its own columns give. Every read and write takes the answer of <see cref="RenewalCheckIdentity"/> and throws unless it is "not changed".</para>
/// <para><b>Replacement.</b> A row at a computed id that a successful read shows someone else created or changed is replaced: the delete, at the version
/// read, and the create at the same id are in one transaction. The new row starts empty and keeps, as ids and codes, what the old one held.</para>
/// <para><b>Writes.</b> Only what differs, and conditional on the version read. Everything for one right and slot is one transaction: all or nothing.
/// A fault propagates with nothing concluded.</para>
/// </remarks>
internal sealed class RenewalCheckStore
{
    /// <summary>Two passes count for a finding when they started at least this far apart.</summary>
    internal static readonly TimeSpan BetweenPasses = TimeSpan.FromHours(1);

    /// <summary>This many rows or more is never a complete answer: the rights are read again in two halves, and one right with this many is a fault.</summary>
    internal const int MaxRows = 5000;

    internal const string TooManyRowsCode = "renewal_check.rows.too_many";
    internal const string SameFindingTwiceCode = "renewal_check.results.same_finding_twice";

    /// <summary>The most ids of one kind that a log entry names; the counts are always whole.</summary>
    internal const int IdsInALogEntry = 50;

    private const string CreatedOnColumn = "createdon";

    /// <summary>Two passes make a finding ready, so nothing is counted after the second.</summary>
    internal const int EnoughPasses = 2;

    /// <summary>The codes said once for each Task or row: there the row is part of which finding it is. For any other code the rows are read again with each pass.</summary>
    private static readonly HashSet<string> SaidOfOneRow = new(StringComparer.Ordinal)
    {
        RenewalCheckCodes.TaskChangedOutside, RenewalCheckCodes.TaskMadeBeforeSeal, RenewalCheckCodes.TaskHasNoSeal, RenewalCheckCodes.CompletedNatively,
        RenewalCheckCodes.LookAlikeTask, RenewalCheckCodes.OtherDueDate, RenewalCheckCodes.RowIdTaken,
    };

    private readonly IGenericEntityService _dataverse;

    public RenewalCheckStore(IGenericEntityService dataverse) => _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));

    /// <summary>Every row of these rights, active and inactive alike, whoever wrote it.</summary>
    internal async Task<RenewalCheckRows> ReadAsync(IReadOnlyCollection<Guid> rights, RenewalIdentityAnswer identity, CancellationToken ct)
    {
        var app = identity.Confirmed();
        return new RenewalCheckRows(rights.Count == 0 ? [] : await RowsOfAsync(Column.RightId, [.. rights.Distinct()], app, ct).ConfigureAwait(false));
    }

    /// <summary>
    /// Records what a pass found for one right: one record for each slot that was compared, all in one transaction. Each gives the slot's row, its findings, and the accepted
    /// due dates. A finding the pass no longer has keeps its row, with no first-seen date.
    /// </summary>
    /// <remarks>One transaction for the right and not one for each slot: a finding about the right as a whole belongs to every slot, so its row has one writer.</remarks>
    /// <exception cref="InvalidOperationException">Two results are the same finding (<see cref="SameFindingTwiceCode"/>); nothing was written.</exception>
    internal async Task<RenewalWriteResult> RecordAsync(
        IReadOnlyList<RenewalCheckRecord> ofOneRight, RenewalCheckRows read, RenewalIdentityAnswer identity, CancellationToken ct)
    {
        var app = identity.Confirmed();
        if (ofOneRight.Select(r => r.Key.RightId).Distinct().Count() > 1)
            throw new ArgumentException("One write is about one right.", nameof(ofOneRight));

        var wanted = new WantedRows();
        var ofTheRight = new HashSet<string>(StringComparer.Ordinal);
        foreach (var record in ofOneRight)
        {
            if (record.Outcome.Results.Count(RenewalCheckRecord.IsState) + (record.NotChecked is null ? 0 : 1) > 1)
                throw new InvalidOperationException(SameFindingTwiceCode);

            var slot = wanted.Add(RenewalCheckRowKind.Slot, KeyValues(record.Key));
            (slot[Column.CheckState], slot[Column.ReasonCode]) = record.State;
            slot[Column.Period] = record.Outcome.Remember.ExpectedPeriod;
            (slot[Column.DueDate], slot[Column.StoredDate]) = (record.DueDate, record.Abandoned is null ? null : record.AskedDueDate);
            slot[Column.TaskId] = record.LastTaskId;
            SetStart(slot, record.Key.RightId, record.Start);
            if (record.Key.Slot is null)
            {
                slot[Column.PassStartedOn] = null;
                if (ofOneRight.All(r => r.NotChecked is null))
                    slot[Column.FirstSeenOn] = null; // a complete check of the right
            }

            if (record.Fingerprint is { } fingerprint)
                (slot[Column.Fingerprint], slot[Column.FingerprintPlanner]) = (fingerprint.Value, fingerprint.PlannerNumber);

            foreach (var finding in record.Outcome.Results.Where(r => !RenewalCheckRecord.IsState(r)))
            {
                var whole = record.OfTheRight.Contains(finding.Code);
                if (whole && !ofTheRight.Add(finding.Code))
                    continue;
                AddFinding(FindingKey(record, finding, whole), finding.RowIds, finding.Reason, finding.StoredDate, finding.ExpectedDate ?? finding.LastPayableDay ?? DueDateOf(record, finding.Period));
            }

            foreach (var own in record.Own)
            {
                AddFinding(
                    KeyValues(record.Key with { Slot = own.OfTheRight ? null : own.RowId is { } task ? SlotOf(record, task) : record.Key.Slot },
                        (Column.FindingCode, own.Code), (Column.Period, own.Period), (Column.Member, own.Member), (Column.TaskId, own.RowId)),
                    own.RowIds, own.Reason, null, own.WithoutDueDate ? null : DueDateOf(record, own.Period));
            }

            void AddFinding(Dictionary<string, object?> key, IReadOnlyList<Guid> rows, string? reason, LocalDate? stored, LocalDate? due) =>
                RenewalCheckStore.AddFinding(wanted, read, key, rows, reason, stored, due, record.PassStartedOn);
        }

        // Only what one period is left out for is said of that period alone: with any other reason the right was not checked.
        if (ofOneRight.FirstOrDefault(r => r.NotChecked is { } code && !RenewalServiceReasons.OfOnePeriod.Contains(code)) is { } notChecked)
            AddNotChecked(wanted, read, notChecked.Key.RightId, notChecked.NotChecked!, notChecked.PassStartedOn);

        // An accepted date is kept once for the right: in the row it is remembered in, else under the slot it is written for. Of the records that hold a date of one Task,
        // the one that compares the Task says what it is. Another row of the Task is emptied below, as any row that is gone.
        foreach (var (record, shown) in ofOneRight.SelectMany(record => record.Outcome.Remember.ShownDates.Select(shown => (record, shown)))
                     .OrderBy(s => s.record.RowSlots.ContainsKey(s.shown.TaskId) ? 0 : s.record.Key.Slot is not null ? 1 : 2)
                     .DistinctBy(s => s.shown.TaskId))
        {
            var kept = read.AcceptedDates(record.Key).FirstOrDefault(r => Column.IdIn(r.Row, Column.TaskId) == shown.TaskId);
            var row = kept is not null
                ? wanted.AddStored(kept)
                : wanted.Add(RenewalCheckRowKind.AcceptedDate, KeyValues(record.Key with { Slot = SlotOf(record, shown.TaskId) }, (Column.TaskId, shown.TaskId)));
            row[Column.StoredDate] = shown.Stored;
            row[Column.DueDate] = shown.Expected;
        }

        foreach (var key in ofOneRight.Select(r => r.Key))
        {
            foreach (var gone in read.Of(key, RenewalCheckRowKind.Finding).Where(r => !wanted.Has(r.Id)).ToList())
                Empty(wanted.AddStored(gone));

            foreach (var gone in read.Of(key, RenewalCheckRowKind.AcceptedDate).Where(r => !wanted.Has(r.Id)).ToList())
            {
                var row = wanted.AddStored(gone);
                (row[Column.StoredDate], row[Column.DueDate]) = (null, null);
            }
        }

        return await WriteAsync(wanted, read, app, ct).ConfigureAwait(false);
    }

    /// <summary>The slots with a start that is made or still to be made, or that could not be decided about (task 405o), by the rows this application wrote.</summary>
    internal async Task<IReadOnlyList<RenewalDueStart>> ReadStartsAsync(RenewalIdentityAnswer identity, CancellationToken ct)
    {
        var app = identity.Confirmed();
        var kinds = new ConditionExpression(Column.StartKind, ConditionOperator.In, [.. RenewalStartKinds.Due.Cast<object>()]);
        var rows = new RenewalCheckRows(await AllRowsAsync([new(Column.Kind, ConditionOperator.Equal, (int)RenewalCheckRowKind.Slot), kinds], app, ct).ConfigureAwait(false));
        return
        [
            .. rows.ById.Values.Where(r => r.Used)
                .Select(r => rows.Slot(new RenewalCheckKey(Column.IdIn(r.Row, Column.RightId)!.Value, Column.CodeIn(r.Row, Column.Slot), Column.IdIn(r.Row, Column.DesignItemId))))
                .Where(s => s?.Start is not null).Select(s => new RenewalDueStart(s!.Key, s.Start!, s.LastStart, s.AskedDueDate ?? s.DueDate)
                {
                    Version = long.TryParse(rows.ById[s.Id].Version, NumberStyles.None, CultureInfo.InvariantCulture, out var version) ? version : 0,
                }),
        ];
    }

    /// <summary>
    /// Keeps what was decided again for one right (task 405o), on the rows its slots have. Nothing else of them is changed: what the slots were found with is the walk's to record. Of a
    /// decision that could not be made that is kept, and the row is written also when it says so already, so that its version says when it was tried last
    /// (<see cref="RenewalDueStart.Version"/>). What was started last and how often stays.
    /// </summary>
    internal async Task<RenewalWriteResult> RecordStartsAsync(IReadOnlyList<RenewalCheckRecord> ofOneRight, RenewalCheckRows read, RenewalIdentityAnswer identity, CancellationToken ct)
    {
        var app = identity.Confirmed();
        var wanted = new WantedRows();
        foreach (var record in ofOneRight)
        {
            if (read.Slot(record.Key) is { } slot && record.Start is { } start)
                SetStart(wanted.AddStored(read.ById[slot.Id], always: start.IsUnread), record.Key.RightId, start);
        }

        return await WriteAsync(wanted, read, app, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Keeps that a right could not be read for its decisions (task 405o), in the same way: on the rows of its slots that a later tick acts on. What the others hold stands until the right is read.
    /// </summary>
    internal async Task<RenewalWriteResult> RecordUndecidedAsync(Guid rightId, RenewalCheckRows read, RenewalIdentityAnswer identity, CancellationToken ct)
    {
        var app = identity.Confirmed();
        var wanted = new WantedRows();
        foreach (var row in read.Of(new RenewalCheckKey(rightId, null), RenewalCheckRowKind.Slot).Where(r => r.Used && RenewalStartKinds.Due.Contains(Column.CodeIn(r.Row, Column.StartKind))))
            SetStart(wanted.AddStored(row, always: true), rightId, new RenewalStartDecision(RenewalStartKind.Wait, RenewalStartCodes.ReadUnavailable));

        return await WriteAsync(wanted, read, app, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Keeps that the start <paramref name="record"/> says is made now (task 405o), before it is made: conditional on the row as it was read for the decision, so of two writers one
    /// makes it. How often a start was made once more is kept with it, for the inputs and the Action of the decision, as the decision counted it (<see cref="RenewalStartDecision.Resent"/>, <see cref="RenewalStartDecision.Mark"/>).
    /// </summary>
    /// <remarks>
    /// It holds for the whole right: the same transaction writes every other slot row the right has, each conditional on its version in that read and with the values it has. So of two writers
    /// that decided about two slots of the right one is refused, by the row the other changed. A slot row that is not this application's own cannot be written so: nothing is kept, and the walk
    /// puts that row right first. The rows are written in the order of their ids, so that two writers do not wait for each other.
    /// </remarks>
    internal async Task<RenewalWriteResult> ClaimStartAsync(RenewalCheckRecord record, DateTimeOffset now, RenewalCheckRows read, RenewalIdentityAnswer identity, CancellationToken ct)
    {
        var app = identity.Confirmed();
        if (record.Start is not { Starts: true } start || start.RunOf(record.Key.RightId) is not { } run)
            throw new ArgumentException("There is nothing to start.", nameof(record));
        var ofTheRight = read.Of(new RenewalCheckKey(record.Key.RightId, null), RenewalCheckRowKind.Slot).OrderBy(r => r.Id).ToList();
        if (read.Slot(record.Key) is not { } slot || ofTheRight.Exists(r => !r.Used))
            return new RenewalWriteResult(RenewalWriteOutcome.Conflict, []);

        var wanted = new WantedRows();
        var row = ofTheRight.Select(r => (r.Id, Values: wanted.AddStored(r, always: true))).ToList().Single(r => r.Id == slot.Id).Values;
        SetStart(row, record.Key.RightId, new RenewalStartDecision(RenewalStartKind.Started));
        (row[Column.LastRunId], row[Column.LastAttemptOn]) = (run, now);
        var of = record.StartInputsOf(start.ActionId!.Value);
        var count = new RenewalKeptCount(start.Mark, start.Resent);
        if (slot.CountFor(of) is { } kept ? kept != count : count.Times != 0)
            (row[Column.Attempts], row[Column.AttemptsOf]) = (start.Resent, RenewalSlotRow.AttemptsOfText(of, start.Mark));

        return await WriteAsync(wanted, read, app, ct).ConfigureAwait(false);
    }

    private static void SetStart(Values row, Guid rightId, RenewalStartDecision? start) =>
        (row[Column.StartKind], row[Column.StartCode], row[Column.StartRunId]) = (RenewalStartKinds.CodeOf(start), start?.Code, start?.RunOf(rightId));

    /// <summary>
    /// Keeps that a right could not be checked, with why, on the row it has with no slot. Everything else that is known about it stays as it is. When that row says so
    /// already, the right could not be checked twice in a row: that is a finding, with the earliest due date that is known of the right. The row also keeps the start of the
    /// pass, so that <see cref="ReadNotCheckedAsync"/> finds the right again, whichever instance runs the next tick, and since when the right could not be checked
    /// (<see cref="RenewalSlotRow.NotCheckedSince"/>): only a complete check of it sets that back. The days on which the row of its family was not found are not counted.
    /// </summary>
    /// <param name="unsettled">For a right whose family is not known: the due date, where one is known, of each sign of a period that is not settled. With any, the finding is
    /// <see cref="RenewalOwnCodes.RightFamilyUnknown"/> from the first pass on; with none, that finding goes. Null for every other right: that finding stays as it is.</param>
    internal async Task<RenewalWriteResult> RecordNotCheckedAsync(
        Guid rightId, string reason, DateTimeOffset passStartedOn, RenewalCheckRows read, RenewalIdentityAnswer identity, CancellationToken ct, IReadOnlyList<LocalDate?>? unsettled = null)
    {
        var app = identity.Confirmed();
        var wanted = new WantedRows();
        var key = new RenewalCheckKey(rightId, null);
        AddNotChecked(wanted, read, rightId, reason, passStartedOn, unsettled);
        if (unsettled is not null)
        {
            // One of the two is said of the right, never both.
            foreach (var gone in read.Of(key, RenewalCheckRowKind.Finding).Where(r => !wanted.Has(r.Id)
                         && Column.CodeIn(r.Row, Column.FindingCode) is RenewalOwnCodes.RightFamilyUnknown or RenewalOwnCodes.CouldNotCheck).ToList())
                Empty(wanted.AddStored(gone));
        }

        return await WriteAsync(wanted, read, app, ct).ConfigureAwait(false);
    }

    /// <summary>The right's row with no slot, as the one of a right that could not be checked, and its finding once that was so twice.</summary>
    private static void AddNotChecked(WantedRows wanted, RenewalCheckRows read, Guid rightId, string reason, DateTimeOffset passStartedOn, IReadOnlyList<LocalDate?>? unsettled = null)
    {
        var key = new RenewalCheckKey(rightId, null);
        var before = read.Slot(key);
        var row = wanted.AddOrTake(RenewalCheckRowKind.Slot, KeyValues(key));
        (row[Column.CheckState], row[Column.ReasonCode], row[Column.PassStartedOn]) = (RenewalOwnCodes.CouldNotCheck, reason, passStartedOn);
        row[Column.FirstSeenOn] = reason == RenewalReadCodes.FamilyNotFound ? LaterBy(before) : before?.NotCheckedSince ?? passStartedOn;
        if (unsettled is { Count: > 0 })
        {
            AddFinding(wanted, read, KeyValues(key, (Column.FindingCode, RenewalOwnCodes.RightFamilyUnknown)), [], null, null, unsettled.Min(), passStartedOn);
        }
        else if (before?.State == RenewalOwnCodes.CouldNotCheck)
        {
            var due = read.SlotsOf(rightId).Select(slot => read.Slot(key with { Slot = slot })?.DueDate).Min();
            AddFinding(wanted, read, KeyValues(key, (Column.FindingCode, RenewalOwnCodes.CouldNotCheck)), [], reason, null, due, passStartedOn);
        }

        // A day without the family is not counted: the first day, when there is one, moves on by the time since the pass before this one.
        DateTimeOffset? LaterBy(RenewalSlotRow? slot)
        {
            if (slot?.NotCheckedSince is not { } since)
                return null;
            var moved = since + (Column.InstantIn(read.ById[slot.Id].Row, Column.PassStartedOn) is { } last ? Column.ToSecond(passStartedOn) - last : TimeSpan.FromDays(1));
            return moved > passStartedOn ? passStartedOn : moved;
        }
    }

    /// <summary>What the row of a finding holds once no pass has the finding any more.</summary>
    private static void Empty(Values row) =>
        (row[Column.ReasonCode], row[Column.StoredDate], row[Column.DueDate], row[Column.FirstSeenOn], row[Column.PassesSeen]) = (null, null, null, null, 0);

    /// <summary>
    /// Keeps what the check knows of the right's finding Task and of its lines (task 405m), in one transaction. A stored line that is not in <paramref name="lines"/> keeps its row,
    /// with no state and no dates.
    /// </summary>
    /// <exception cref="InvalidOperationException">Two lines are the same line (<see cref="SameFindingTwiceCode"/>); nothing was written.</exception>
    internal async Task<RenewalWriteResult> RecordFindingTaskAsync(
        Guid rightId, RenewalFindingTaskRow task, IReadOnlyCollection<RenewalFindingLineRow> lines, RenewalCheckRows read, RenewalIdentityAnswer identity, CancellationToken ct)
    {
        var app = identity.Confirmed();
        var wanted = new WantedRows();
        var row = wanted.Add(RenewalCheckRowKind.FindingTask, RightKey(rightId));
        (row[Column.FindingTaskId], row[Column.FindingGeneration], row[Column.CheckState]) = (task.TaskId, task.Generation, task.State);
        (row[Column.Fingerprint], row[Column.FindingAssignee], row[Column.FindingAsked]) = (task.TextHash, task.Assigned, task.Asked);

        foreach (var line in lines)
        {
            var kept = wanted.Add(RenewalCheckRowKind.FindingLine, RightKey(rightId, (Column.Period, line.Period), (Column.Member, line.Member)));
            kept[Column.CheckState] = line.IsQuiet ? RenewalFindingTaskStates.LineQuiet : RenewalFindingTaskStates.LineShown;
            (kept[Column.DueDate], kept[Column.QuietUntil]) = (line.ShownDate, line.QuietUntil);
        }

        foreach (var gone in read.OfRight(rightId, RenewalCheckRowKind.FindingLine).Where(r => !wanted.Has(r.Id)).ToList())
        {
            var kept = wanted.AddStored(gone);
            (kept[Column.CheckState], kept[Column.DueDate], kept[Column.QuietUntil]) = (null, null, null);
        }

        return await WriteAsync(wanted, read, app, ct).ConfigureAwait(false);

        static Dictionary<string, object?> RightKey(Guid right, params (string Column, object? Value)[] more)
        {
            var values = new Dictionary<string, object?>(StringComparer.Ordinal) { [Column.RightId] = Column.ValueOf(Column.RightId, right) };
            foreach (var (column, value) in more)
                values[column] = Column.ValueOf(column, value);
            return values;
        }
    }

    /// <summary>The rights that could not be checked when the pass that started at <paramref name="passStartedOn"/> asked last, by the rows this application wrote, each with
    /// since when it is a finding: <see cref="RenewalOwnCodes.CouldNotCheck"/>, or <see cref="RenewalOwnCodes.RightFamilyUnknown"/> for a right whose family's row was not found. A right that
    /// could not be checked for another reason can have the second one from an earlier pass, which says nothing of this one.</summary>
    internal async Task<IReadOnlyList<RenewalNotChecked>> ReadNotCheckedAsync(DateTimeOffset passStartedOn, RenewalIdentityAnswer identity, CancellationToken ct)
    {
        var app = identity.Confirmed();
        var start = Column.ToSecond(passStartedOn);
        var slots = await AllRowsAsync(
            [
                new(Column.Kind, ConditionOperator.Equal, (int)RenewalCheckRowKind.Slot), new(Column.CheckState, ConditionOperator.Equal, RenewalOwnCodes.CouldNotCheck),
                new(Column.Slot, ConditionOperator.Null), new(Column.PassStartedOn, ConditionOperator.NotNull),
            ], app, ct).ConfigureAwait(false);
        var rights = slots.Where(r => r.Used && Column.InstantIn(r.Row, Column.PassStartedOn) == start)
            .Select(r => (Id: Column.IdIn(r.Row, Column.RightId)!.Value, Reason: Column.CodeIn(r.Row, Column.ReasonCode), Since: Column.InstantIn(r.Row, Column.FirstSeenOn))).ToList();
        if (rights.Count == 0)
            return [];

        var findings = await AllRowsAsync(
            [
                new(Column.Kind, ConditionOperator.Equal, (int)RenewalCheckRowKind.Finding),
                new(Column.FindingCode, ConditionOperator.In, RenewalOwnCodes.CouldNotCheck, RenewalOwnCodes.RightFamilyUnknown), new(Column.FirstSeenOn, ConditionOperator.NotNull),
            ], app, ct).ConfigureAwait(false);
        var since = findings.Where(r => r.Used).ToLookup(r => Column.IdIn(r.Row, Column.RightId));
        return
        [
            .. rights.Select(right => new RenewalNotChecked(right.Id, since[right.Id]
                .Where(f => right.Reason == RenewalReadCodes.FamilyNotFound || Column.CodeIn(f.Row, Column.FindingCode) == RenewalOwnCodes.CouldNotCheck)
                .Min(f => Column.InstantIn(f.Row, Column.FirstSeenOn))) { Reason = right.Reason, Since = right.Since }),
        ];
    }

    /// <summary>Every row that names one of <paramref name="tasks"/>: the findings of rights, and those of single Tasks.</summary>
    internal async Task<RenewalCheckRows> ReadOfTasksAsync(IReadOnlyCollection<Guid> tasks, RenewalIdentityAnswer identity, CancellationToken ct)
    {
        var app = identity.Confirmed();
        return new RenewalCheckRows(tasks.Count == 0 ? [] : await RowsOfAsync(Column.TaskId, [.. tasks.Distinct()], app, ct).ConfigureAwait(false));
    }

    /// <summary>
    /// Records what the walk over the open engine Tasks saw, one row for each Task and all in one transaction. The row names the Task and no right. Another code than the stored one is
    /// a new finding. A Task whose seal could not be asked keeps what is stored of it, marked as seen by this pass.
    /// </summary>
    internal async Task<RenewalWriteResult> RecordTasksAsync(
        IReadOnlyCollection<RenewalTaskSeen> seen, DateTimeOffset passStartedOn, RenewalCheckRows read, RenewalIdentityAnswer identity, CancellationToken ct)
    {
        var app = identity.Confirmed();
        var stored = read.TaskFindings().ToDictionary(f => f.TaskId);
        var wanted = new WantedRows();
        foreach (var (taskId, code) in seen)
        {
            var before = stored.GetValueOrDefault(taskId);
            if ((code ?? before?.Code) is not { } says)
                continue;
            var row = wanted.Add(RenewalCheckRowKind.TaskFinding, new Dictionary<string, object?>(StringComparer.Ordinal) { [Column.TaskId] = Column.ValueOf(Column.TaskId, taskId) });
            row[Column.FindingCode] = says;
            row[Column.PassStartedOn] = passStartedOn;
            (row[Column.FirstSeenOn], row[Column.PassesSeen]) = before is null || code is null
                ? (before?.FirstSeenOn ?? passStartedOn, before?.PassesSeen ?? 1)
                : Seen(before.Code == says ? read.ById[before.Id] : null, passStartedOn);
        }

        return await WriteAsync(wanted, read, app, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Once the walk has seen every open engine Task: the findings about Tasks it did not see as not verified. Their Tasks are verified, closed or gone, or a right's finding names them
    /// now. A finding that someone else changed is among them.
    /// </summary>
    internal async Task<RenewalCheckRows> ReadTasksNotSeenAsync(DateTimeOffset passStartedOn, RenewalIdentityAnswer identity, CancellationToken ct)
    {
        var app = identity.Confirmed();
        var start = Column.ToSecond(passStartedOn);
        var rows = await AllRowsAsync(
            [new(Column.Kind, ConditionOperator.Equal, (int)RenewalCheckRowKind.TaskFinding), new(Column.FirstSeenOn, ConditionOperator.NotNull)], app, ct).ConfigureAwait(false);
        return new RenewalCheckRows(rows.Where(r => r.Key is not null && !(r.Used && Column.InstantIn(r.Row, Column.PassStartedOn) == start)));
    }

    /// <summary>Clears <paramref name="findings"/> about single Tasks, in one transaction: each row stays, with no code and no first-seen date.</summary>
    internal async Task<RenewalWriteResult> ClearTasksAsync(IReadOnlyCollection<StoredCheckRow> findings, RenewalCheckRows read, RenewalIdentityAnswer identity, CancellationToken ct)
    {
        var app = identity.Confirmed();
        var wanted = new WantedRows();
        foreach (var finding in findings)
        {
            var row = wanted.AddStored(finding);
            (row[Column.FindingCode], row[Column.PassStartedOn], row[Column.FirstSeenOn], row[Column.PassesSeen]) = (null, null, null, 0);
        }

        return await WriteAsync(wanted, read, app, ct).ConfigureAwait(false);
    }

    /// <summary>For the one log entry of a pass: the rows that were replaced since it started, and those that someone else created or changed last. The first ids of each.</summary>
    internal async Task<RenewalRowsNotOwn> ReadRowsNotOwnAsync(DateTimeOffset passStartedOn, RenewalIdentityAnswer identity, CancellationToken ct)
    {
        var app = identity.Confirmed();
        var replaced = Query(IdsInALogEntry);
        replaced.Criteria.AddCondition(Column.ReplacedVersion, ConditionOperator.NotNull);
        replaced.Criteria.AddCondition(CreatedOnColumn, ConditionOperator.GreaterEqual, Column.ToSecond(passStartedOn).UtcDateTime);
        var left = Query(IdsInALogEntry);
        left.Criteria.FilterOperator = LogicalOperator.Or;
        left.Criteria.AddCondition(RunRecorder.CreatedByColumn, ConditionOperator.NotEqual, app);
        left.Criteria.AddCondition(RunRecorder.ModifiedByColumn, ConditionOperator.NotEqual, app);
        return new RenewalRowsNotOwn(
            [.. (await ReadRowsAsync(replaced, app, ct).ConfigureAwait(false)).Select(r => r.Id)], [.. (await ReadRowsAsync(left, app, ct).ConfigureAwait(false)).Select(r => r.Id)]);
    }

    /// <summary>The state of the pass. Its <see cref="RenewalPassStateRead.State"/> is null when there is no row, or one this application did not write.</summary>
    internal async Task<RenewalPassStateRead> ReadRunStateAsync(RenewalIdentityAnswer identity, CancellationToken ct)
    {
        var app = identity.Confirmed();
        var query = Query();
        query.Criteria.FilterOperator = LogicalOperator.Or;
        query.Criteria.AddCondition(Column.RowId, ConditionOperator.Equal, Column.RunStateId);
        query.Criteria.AddCondition(Column.Kind, ConditionOperator.Equal, (int)RenewalCheckRowKind.OfficeCount);
        var rows = await ReadRowsAsync(query, app, ct).ConfigureAwait(false);
        if (rows.Count >= MaxRows)
            throw new InvalidOperationException(TooManyRowsCode);

        var read = new RenewalCheckRows(rows);
        return new RenewalPassStateRead(read.ById.GetValueOrDefault(Column.RunStateId) is { Used: true } stored ? StateOf(stored.Row, read) : null, read);
    }

    /// <summary>
    /// The times of the pass alone (task 405m), for a caller that starts nothing: one read of the run-state row that names three dates and who wrote the row. It takes the current
    /// identity and not the answer about it, because a row of another one is itself an answer here: not trusted. A fault propagates.
    /// </summary>
    internal async Task<RenewalPassTimes> ReadPassTimesAsync(Guid app, CancellationToken ct)
    {
        var query = new QueryExpression(Column.Table)
        {
            ColumnSet = new ColumnSet(
                Column.PassStartedOn, Column.PassEndedOn, Column.FirstTryOn,
                RunRecorder.CreatedByColumn, RunRecorder.ModifiedByColumn, RunRecorder.CreatedOnBehalfByColumn, RunRecorder.ModifiedOnBehalfByColumn),
            TopCount = 1,
        };
        query.Criteria.AddCondition(Column.RowId, ConditionOperator.Equal, Column.RunStateId);
        var found = await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false) ?? throw new InvalidOperationException("The read of the run state returned no collection.");
        if (found.Entities.SingleOrDefault() is not { } row)
            return new RenewalPassTimes(true, null, null);
        if (RunRecorder.IntegrityOf(row, app) != RunIntegrity.Intact)
            return new RenewalPassTimes(false, null, null);
        return Column.InstantIn(row, Column.PassEndedOn) is { } ended
            ? new RenewalPassTimes(true, ended, null)
            : new RenewalPassTimes(true, null, Column.InstantIn(row, Column.FirstTryOn) ?? Column.InstantIn(row, Column.PassStartedOn));
    }

    /// <summary>The one written form of <see cref="RenewalPassState.RightsNotKept"/> in the reason code of the run-state row; null for none.</summary>
    private static string? NotKeptText(int count) =>
        count == 0 ? null : string.Create(CultureInfo.InvariantCulture, $"{RenewalServiceReasons.MemoryUnavailable}:{count}");

    /// <summary>The one reader of that form: 0 for an empty column, null for any text that <see cref="NotKeptText"/> does not write.</summary>
    private static int? RightsNotKeptIn(string? reason)
    {
        if (reason is null)
            return 0;
        return int.TryParse(reason.AsSpan(reason.LastIndexOf(':') + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var count) && NotKeptText(count) == reason ? count : null;
    }

    /// <summary>Keeps the state of the pass and the counts by office. One write: all or nothing.</summary>
    internal async Task<RenewalWriteResult> WriteRunStateAsync(RenewalPassState state, RenewalPassStateRead read, RenewalIdentityAnswer identity, CancellationToken ct)
    {
        var app = identity.Confirmed();
        var wanted = new WantedRows();
        var row = wanted.AddRunState();
        row[Column.PassStartedOn] = state.PassStartedOn;
        row[Column.PassEndedOn] = state.PassEndedOn;
        row[Column.FirstTryOn] = state.FirstTryOn;
        (row[Column.RightPosition], row[Column.RightWalkDoneOn]) = (state.Rights.Position, state.Rights.DoneOn);
        (row[Column.TaskPosition], row[Column.TaskWalkDoneOn]) = (state.Tasks.Position, state.Tasks.DoneOn);
        (row[Column.ActionPosition], row[Column.ActionWalkDoneOn]) = (state.Actions.Position, state.Actions.DoneOn);
        foreach (var (column, count) in CountsOf(state.Counts))
            row[column] = count;
        row[Column.SealCheck] = state.SealChecked ? RenewalYesNo.Yes : RenewalYesNo.No;
        row[Column.SealAlert] = state.MissingSealAlertRaised ? RenewalYesNo.Yes : RenewalYesNo.No;
        row[Column.SealEarliestDue] = state.MissingSealEarliestDue;
        row[Column.OldestUncheckedRight] = state.OldestUncheckedRight;
        row[Column.ReasonCode] = state.OtherReason ?? NotKeptText(state.RightsNotKept ?? throw new InvalidOperationException("The state has neither the number of rights nor another reason."));
        row[Column.Mode] = state.Mode;
        row[Column.Release] = state.ReleaseId;
        row[Column.Fingerprint] = Column.InstantCode(state.SealStart);

        foreach (var (office, count) in state.NoRuleByOffice)
        {
            var counted = wanted.Add(RenewalCheckRowKind.OfficeCount, new Dictionary<string, object?>(StringComparer.Ordinal) { [Column.OfficeCode] = Column.ValueOf(Column.OfficeCode, office) });
            (counted[Column.CountNoRule], counted[Column.PassStartedOn]) = (count, state.PassStartedOn);
        }

        foreach (var gone in read.Rows.ById.Values.Where(r => r.Kind == RenewalCheckRowKind.OfficeCount && r.Key is not null && !wanted.Has(r.Id)).ToList())
        {
            var counted = wanted.AddStored(gone);
            (counted[Column.CountNoRule], counted[Column.PassStartedOn]) = (0, state.PassStartedOn);
        }

        return await WriteAsync(wanted, read.Rows, app, ct).ConfigureAwait(false);
    }

    /// <summary>The run-state row's creator, for <see cref="RenewalCheckIdentity"/>, which asks before anything here is trusted. Null: there is no such row.</summary>
    internal async Task<RunStateCreator?> RunStateCreatorAsync(CancellationToken ct)
    {
        var row = (await RowsByIdAsync([Column.RunStateId], Guid.Empty, ct).ConfigureAwait(false)).SingleOrDefault()?.Row;
        return row is null ? null : new RunStateCreator(row.GetAttributeValue<EntityReference>(RunRecorder.CreatedByColumn)?.Id);
    }

    /// <summary>
    /// Keeps the alert that the application's identity changed, at an id computed from the current identity. False when this identity said it already;
    /// true when it is still to be said. A row there that this identity did not create is left as it is and does not count as said. No other row is
    /// read or written.
    /// </summary>
    internal async Task<bool> RaiseIdentityAlertAsync(Guid app, CancellationToken ct)
    {
        var id = Column.IdentityAlertId(app);
        if ((await RowsByIdAsync([id], app, ct).ConfigureAwait(false)).SingleOrDefault() is { } stored)
            return stored.Integrity is not (RunIntegrity.Intact or RunIntegrity.ForeignModified);
        try
        {
            await _dataverse.CreateAsync(NewRow(id, RenewalCheckRowKind.IdentityAlert, new Dictionary<string, object?>()), ct).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (OutboxService.IsDuplicateRow(ex))
        {
            return false;
        }
    }

    /// <summary>The key columns a <paramref name="key"/> gives, in their stored form.</summary>
    internal static Dictionary<string, object?> KeyValues(RenewalCheckKey key, params (string Column, object? Value)[] more)
    {
        var values = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            [Column.RightId] = Column.ValueOf(Column.RightId, key.RightId),
            [Column.Slot] = Column.ValueOf(Column.Slot, key.Slot),
            [Column.DesignItemId] = Column.ValueOf(Column.DesignItemId, key.DesignItemId),
        };
        foreach (var (column, value) in more)
            values[column] = Column.ValueOf(column, value);
        return values;
    }

    private static void AddFinding(
        WantedRows wanted, RenewalCheckRows read, Dictionary<string, object?> key, IReadOnlyList<Guid> rows, string? reason, LocalDate? stored, LocalDate? due,
        DateTimeOffset passStartedOn)
    {
        var row = wanted.Add(RenewalCheckRowKind.Finding, key);
        row[Column.ReasonCode] = reason;
        row[Column.StoredDate] = stored;
        row[Column.DueDate] = due;
        (row[Column.FirstSeenOn], row[Column.PassesSeen]) = Seen(read.ById.GetValueOrDefault(wanted.LastId), passStartedOn);
        wanted.RowsOfFindings[wanted.LastId] = rows;
    }

    /// <summary>The due date of the period a finding is about; of the expected one when it is about none.</summary>
    private static LocalDate? DueDateOf(RenewalCheckRecord record, int? period) =>
        period is null || period == record.Period ? record.DueDate : record.DueDates.TryGetValue(period.Value, out var due) ? due : null;

    /// <summary>
    /// Which finding a result is: the right, slot and design item, the code, the period and the three through-periods, the member, and the row for a code
    /// that is said once for each row. The reason and the dates are not part of it.
    /// </summary>
    private static Dictionary<string, object?> FindingKey(RenewalCheckRecord record, RenewalCheckResult finding, bool ofTheRight) => KeyValues(
        record.Key with { Slot = ofTheRight ? null : finding.RowIds.Select(id => SlotOf(record, id)).FirstOrDefault(s => s is not null) ?? record.Key.Slot },
        (Column.FindingCode, finding.Code),
        (Column.Period, finding.Period),
        (Column.ThroughPeriod, finding.ThroughPeriod),
        (Column.StoredThroughPeriod, finding.StoredThroughPeriod),
        (Column.ExpectedThroughPeriod, finding.ExpectedThroughPeriod),
        (Column.Member, finding.Member),
        (Column.TaskId, SaidOfOneRow.Contains(finding.Code) && finding.RowIds is [var only] ? only : null));

    private static string? SlotOf(RenewalCheckRecord record, Guid rowId) => record.Key.Slot ?? record.RowSlots.GetValueOrDefault(rowId);

    /// <summary>First seen by this pass, unless this application's own row says an earlier one saw it. The second pass counts once it is far enough from the first.</summary>
    private static (DateTimeOffset FirstSeenOn, int PassesSeen) Seen(StoredCheckRow? stored, DateTimeOffset passStartedOn)
    {
        if (stored is not { Used: true } || Column.InstantIn(stored.Row, Column.FirstSeenOn) is not { } first)
            return (passStartedOn, 1);
        return (first, Column.CountIn(stored.Row, Column.PassesSeen) >= EnoughPasses || Column.ToSecond(passStartedOn) - first >= BetweenPasses ? EnoughPasses : 1);
    }

    private static RenewalPassState StateOf(Entity row, RenewalCheckRows read) => new()
    {
        PassStartedOn = Column.InstantIn(row, Column.PassStartedOn) ?? DateTimeOffset.MinValue,
        PassEndedOn = Column.InstantIn(row, Column.PassEndedOn),
        FirstTryOn = Column.InstantIn(row, Column.FirstTryOn),
        Rights = new RenewalWalk(Column.IdIn(row, Column.RightPosition), Column.InstantIn(row, Column.RightWalkDoneOn)),
        Tasks = new RenewalWalk(Column.IdIn(row, Column.TaskPosition), Column.InstantIn(row, Column.TaskWalkDoneOn)),
        Actions = new RenewalWalk(Column.IdIn(row, Column.ActionPosition), Column.InstantIn(row, Column.ActionWalkDoneOn)),
        Counts = new RenewalPassCounts
        {
            Planned = Column.CountIn(row, Column.CountPlanned),
            Equal = Column.CountIn(row, Column.CountEqual),
            ToStart = Column.CountIn(row, Column.CountToStart),
            ToShow = Column.CountIn(row, Column.CountToShow),
            CouldNotPlan = Column.CountIn(row, Column.CountCouldNotPlan),
            CouldNotCheck = Column.CountIn(row, Column.CountCouldNotCheck),
            NoRule = Column.CountIn(row, Column.CountNoRule),
            RowsIgnored = Column.CountIn(row, Column.CountIgnored),
            RowsReplaced = Column.CountIn(row, Column.CountReplaced),
            CompletedNatively = Column.CountIn(row, Column.CountNative),
            Acknowledged = Column.CountIn(row, Column.CountAcknowledged),
            SealMismatch = Column.CountIn(row, Column.CountSealMismatch),
            MadeBeforeSeal = Column.CountIn(row, Column.CountBeforeSeal),
            HasNoSeal = Column.CountIn(row, Column.CountNoSeal),
            MissingSealDueSoon = Column.CountIn(row, Column.CountSealDueSoon),
            MissingSealNoPeriod = Column.CountIn(row, Column.CountSealNoPeriod),
            FindingTasksMade = Column.CountIn(row, Column.CountFindingMade),
            FindingTasksReopened = Column.CountIn(row, Column.CountFindingReopened),
            FindingTasksClosed = Column.CountIn(row, Column.CountFindingClosed),
            FindingTasksNotOwn = Column.CountIn(row, Column.CountFindingNotOwn),
            FindingTasksWithoutOwner = Column.CountIn(row, Column.CountFindingNoOwner),
            FindingTasksNotDone = Column.CountIn(row, Column.CountFindingNotDone),
            FindingLinesQuiet = Column.CountIn(row, Column.CountLinesQuiet),
            FindingAssigneesNone = Column.CountIn(row, Column.CountAssigneeNone),
            FindingAssigneesRefused = Column.CountIn(row, Column.CountAssigneeRefused),
            FindingAssigneesNotAnswered = Column.CountIn(row, Column.CountAssigneeNotAnswered),
            FindingTasksUnassigned = Column.CountIn(row, Column.CountFindingUnassigned),
        },
        SealChecked = IsYes(row, Column.SealCheck),
        MissingSealAlertRaised = IsYes(row, Column.SealAlert),
        RightsNotKept = RightsNotKeptIn(Column.CodeIn(row, Column.ReasonCode)),
        OtherReason = RightsNotKeptIn(Column.CodeIn(row, Column.ReasonCode)) is null ? Column.CodeIn(row, Column.ReasonCode) : null,
        MissingSealEarliestDue = Column.DateIn(row, Column.SealEarliestDue),
        OldestUncheckedRight = Column.IdIn(row, Column.OldestUncheckedRight),
        Mode = row.GetAttributeValue<OptionSetValue>(Column.Mode)?.Value is { } mode && Enum.IsDefined((RenewalCheckMode)mode) ? (RenewalCheckMode)mode : RenewalCheckMode.Off,
        ReleaseId = Column.CodeIn(row, Column.Release),
        SealStart = Column.InstantCodeIn(row, Column.Fingerprint),
        NoRuleByOffice = read.ById.Values
            .Where(r => r.Kind == RenewalCheckRowKind.OfficeCount && r.Used && Column.CountIn(r.Row, Column.CountNoRule) > 0)
            .ToDictionary(r => Column.CodeIn(r.Row, Column.OfficeCode)!, r => Column.CountIn(r.Row, Column.CountNoRule), StringComparer.Ordinal),
    };

    private static IEnumerable<(string Column, int Count)> CountsOf(RenewalPassCounts counts) =>
    [
        (Column.CountPlanned, counts.Planned),
        (Column.CountEqual, counts.Equal),
        (Column.CountToStart, counts.ToStart),
        (Column.CountToShow, counts.ToShow),
        (Column.CountCouldNotPlan, counts.CouldNotPlan),
        (Column.CountCouldNotCheck, counts.CouldNotCheck),
        (Column.CountNoRule, counts.NoRule),
        (Column.CountIgnored, counts.RowsIgnored),
        (Column.CountReplaced, counts.RowsReplaced),
        (Column.CountNative, counts.CompletedNatively),
        (Column.CountAcknowledged, counts.Acknowledged),
        (Column.CountSealMismatch, counts.SealMismatch),
        (Column.CountBeforeSeal, counts.MadeBeforeSeal),
        (Column.CountNoSeal, counts.HasNoSeal),
        (Column.CountSealDueSoon, counts.MissingSealDueSoon),
        (Column.CountSealNoPeriod, counts.MissingSealNoPeriod),
        (Column.CountFindingMade, counts.FindingTasksMade),
        (Column.CountFindingReopened, counts.FindingTasksReopened),
        (Column.CountFindingClosed, counts.FindingTasksClosed),
        (Column.CountFindingNotOwn, counts.FindingTasksNotOwn),
        (Column.CountFindingNoOwner, counts.FindingTasksWithoutOwner),
        (Column.CountFindingNotDone, counts.FindingTasksNotDone),
        (Column.CountLinesQuiet, counts.FindingLinesQuiet),
        (Column.CountAssigneeNone, counts.FindingAssigneesNone),
        (Column.CountAssigneeRefused, counts.FindingAssigneesRefused),
        (Column.CountAssigneeNotAnswered, counts.FindingAssigneesNotAnswered),
        (Column.CountFindingUnassigned, counts.FindingTasksUnassigned),
    ];

    private static bool IsYes(Entity row, string column) => row.GetAttributeValue<OptionSetValue>(column)?.Value == (int)RenewalYesNo.Yes;

    // ── writing ─────────────────────────────────────────────────────────────────────────────────────────────────────

    private async Task<RenewalWriteResult> WriteAsync(WantedRows wanted, RenewalCheckRows read, Guid app, CancellationToken ct)
    {
        // An id the read did not give is looked for by itself first: its row may name another right by now.
        var notRead = wanted.Rows.Keys.Where(id => !read.ById.ContainsKey(id)).ToList();
        var found = notRead.Count == 0 ? [] : (await RowsByIdAsync(notRead, app, ct).ConfigureAwait(false)).ToDictionary(r => r.Id);

        var requests = new List<OrganizationRequest>();
        var replaced = new List<Guid>();
        foreach (var (id, (kind, values)) in wanted.Rows)
        {
            var stored = read.ById.GetValueOrDefault(id) ?? found.GetValueOrDefault(id);
            if (stored is null)
            {
                requests.Add(new CreateRequest { Target = NewRow(id, kind, values) });
                continue;
            }

            if (stored.Integrity == RunIntegrity.Unverified || stored.Version is not { } version)
                return new RenewalWriteResult(RenewalWriteOutcome.WriterUnknown, []);

            if (stored.Integrity != RunIntegrity.Intact)
            {
                requests.Add(new DeleteRequest
                {
                    Target = new EntityReference(RenewalCheckColumns.Table, id) { RowVersion = version },
                    ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches,
                });
                requests.Add(new CreateRequest { Target = InPlaceOf(stored, version, NewRow(id, kind, values)) });
                replaced.Add(id);
                continue;
            }

            // Written by this application after the read: the next pass reads it.
            if (found.ContainsKey(id))
                return new RenewalWriteResult(RenewalWriteOutcome.Conflict, []);

            var changes = new Entity(RenewalCheckColumns.Table, id) { RowVersion = version };
            foreach (var (column, value) in values)
            {
                if (!Column.Same(stored.Row.GetAttributeValue<object?>(column), value))
                    changes[column] = value;
            }

            // A row that is written in any case is written with its kind, which no write changes.
            if (changes.Attributes.Count == 0 && wanted.Always.Contains(id))
                changes[Column.Kind] = Column.ValueOf(Column.Kind, kind);
            if (changes.Attributes.Count > 0)
                requests.Add(new UpdateRequest { Target = changes, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches });
        }

        if (requests.Count == 0)
            return new RenewalWriteResult(RenewalWriteOutcome.Unchanged, []) { Findings = wanted.Findings() };

        try
        {
            await _dataverse.ExecuteTransactionAsync(requests, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (DataverseConcurrencyFault.IsVersionMismatch(ex) || OutboxService.IsDuplicateRow(ex) || RecordContainerResolver.IsRecordNotFoundInChain(ex))
        {
            return new RenewalWriteResult(RenewalWriteOutcome.Conflict, []);
        }

        return new RenewalWriteResult(RenewalWriteOutcome.Written, replaced) { Findings = wanted.Findings() };
    }

    private static Entity NewRow(Guid id, RenewalCheckRowKind kind, IReadOnlyDictionary<string, object?> values)
    {
        // Named by the constant, as in the update above: the scans of the writes read which table it is.
        var row = new Entity(RenewalCheckColumns.Table, id) { [Column.Name] = id.ToString("D"), [Column.Kind] = Column.ValueOf(Column.Kind, kind) };
        foreach (var (column, value) in values)
        {
            if (value is not null)
                row[column] = value;
        }

        return row;
    }

    /// <summary>The new row with what the old one held: who created it, who changed it last, its version, and its state and finding codes.</summary>
    private static Entity InPlaceOf(StoredCheckRow old, string version, Entity row)
    {
        row[Column.ReplacedCreator] = Column.ValueOf(Column.ReplacedCreator, old.Row.GetAttributeValue<EntityReference>(RunRecorder.CreatedByColumn)?.Id);
        row[Column.ReplacedModifier] = Column.ValueOf(Column.ReplacedModifier, old.Row.GetAttributeValue<EntityReference>(RunRecorder.ModifiedByColumn)?.Id);
        row[Column.ReplacedVersion] = Column.ValueOf(Column.ReplacedVersion, version);
        row[Column.ReplacedState] = Column.ValueOf(Column.ReplacedState, Column.CodeOrMark(old.Row.GetAttributeValue<string>(Column.CheckState)));
        row[Column.ReplacedFinding] = Column.ValueOf(Column.ReplacedFinding, Column.CodeOrMark(old.Row.GetAttributeValue<string>(Column.FindingCode)));
        return row;
    }

    // ── reading ─────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The rows whose <paramref name="column"/> names one of <paramref name="ids"/>, asked again in two halves when one answer cannot hold them.</summary>
    private async Task<IReadOnlyList<StoredCheckRow>> RowsOfAsync(string column, IReadOnlyList<Guid> ids, Guid app, CancellationToken ct)
    {
        var query = Query();
        query.Criteria.AddCondition(column, ConditionOperator.In, ids.Select(r => (object)r.ToString("D")).ToArray());
        var rows = await ReadRowsAsync(query, app, ct).ConfigureAwait(false);
        if (rows.Count < MaxRows)
            return rows;
        if (ids.Count == 1)
            throw new InvalidOperationException(TooManyRowsCode);
        var half = ids.Count / 2;
        return [.. await RowsOfAsync(column, [.. ids.Take(half)], app, ct).ConfigureAwait(false), .. await RowsOfAsync(column, [.. ids.Skip(half)], app, ct).ConfigureAwait(false)];
    }

    /// <summary>Every row that meets <paramref name="conditions"/>, over as many reads as it takes, by row id.</summary>
    private async Task<IReadOnlyList<StoredCheckRow>> AllRowsAsync(ConditionExpression[] conditions, Guid app, CancellationToken ct)
    {
        var all = new List<StoredCheckRow>();
        while (true)
        {
            var query = Query();
            query.Criteria.Conditions.AddRange(conditions);
            if (all.Count > 0)
                query.Criteria.AddCondition(Column.RowId, ConditionOperator.GreaterThan, all[^1].Id);
            query.AddOrder(Column.RowId, OrderType.Ascending);
            var rows = await ReadRowsAsync(query, app, ct).ConfigureAwait(false);
            all.AddRange(rows);
            if (rows.Count < MaxRows)
                return all;
        }
    }

    private Task<IReadOnlyList<StoredCheckRow>> RowsByIdAsync(IReadOnlyCollection<Guid> ids, Guid app, CancellationToken ct)
    {
        var query = Query();
        query.Criteria.AddCondition(Column.RowId, ConditionOperator.In, ids.Cast<object>().ToArray());
        return ReadRowsAsync(query, app, ct);
    }

    private static QueryExpression Query(int rows = MaxRows) => new(RenewalCheckColumns.Table) { ColumnSet = new ColumnSet(Column.ReadColumns), TopCount = rows };

    private async Task<IReadOnlyList<StoredCheckRow>> ReadRowsAsync(QueryExpression query, Guid app, CancellationToken ct)
    {
        var answer = await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
        var rows = answer?.Entities ?? throw new InvalidOperationException("The renewal check row read returned no collection.");
        return [.. rows.Select(r => new StoredCheckRow(r, RunRecorder.IntegrityOf(r, app)))];
    }

    /// <summary>The rows one write is to leave, by id, each value in its stored form.</summary>
    private sealed class WantedRows
    {
        private readonly Dictionary<Guid, (RenewalCheckRowKind Kind, IReadOnlyDictionary<string, object?> Values)> _rows = [];

        internal IReadOnlyDictionary<Guid, (RenewalCheckRowKind Kind, IReadOnlyDictionary<string, object?> Values)> Rows => _rows;

        internal Guid LastId { get; private set; }

        /// <summary>The rows each finding of the pass names, by the finding's own id.</summary>
        internal Dictionary<Guid, IReadOnlyList<Guid>> RowsOfFindings { get; } = [];

        internal IReadOnlyList<RenewalRecordedFinding> Findings() =>
        [
            .. RowsOfFindings.Select(f => new RenewalRecordedFinding(RenewalCheckRows.FindingOf(KeyIn(_rows[f.Key].Values), NewRow(f.Key, RenewalCheckRowKind.Finding, _rows[f.Key].Values)), f.Value)),
        ];

        private static RenewalCheckKey KeyIn(IReadOnlyDictionary<string, object?> values) => new(
            Guid.Parse((string)values[Column.RightId]!), values[Column.Slot] as string, values[Column.DesignItemId] is string item ? Guid.Parse(item) : null);

        /// <summary>The rows that are written, each conditional on its version, also when nothing of them changes.</summary>
        internal HashSet<Guid> Always { get; } = [];

        internal bool Has(Guid id) => _rows.ContainsKey(id);

        internal Values Add(RenewalCheckRowKind kind, Dictionary<string, object?> key) => Add(Column.IdOf(kind, key), kind, key);

        /// <summary>As <see cref="Add(RenewalCheckRowKind, Dictionary{string, object?})"/>, or the row as it is when it is there already.</summary>
        internal Values AddOrTake(RenewalCheckRowKind kind, Dictionary<string, object?> key) =>
            _rows.TryGetValue(Column.IdOf(kind, key), out var there) ? new Values((Dictionary<string, object?>)there.Values) : Add(kind, key);

        internal Values AddRunState() => Add(Column.RunStateId, RenewalCheckRowKind.RunState, []);

        /// <summary>A stored row at its own id, to be left with its key and the values set.</summary>
        internal Values AddStored(StoredCheckRow stored, bool always = false)
        {
            if (always)
                Always.Add(stored.Id);
            return Add(stored.Id, stored.Kind!.Value, new(stored.Key!, StringComparer.Ordinal));
        }

        private Values Add(Guid id, RenewalCheckRowKind kind, Dictionary<string, object?> values)
        {
            if (!_rows.TryAdd(id, (kind, values)))
                throw new InvalidOperationException(SameFindingTwiceCode);
            LastId = id;
            return new Values(values);
        }
    }

    /// <summary>Takes each value in the stored form its column holds, and nothing else.</summary>
    private sealed class Values(Dictionary<string, object?> values)
    {
        internal object? this[string column]
        {
            set => values[column] = Column.ValueOf(column, value);
        }
    }
}

/// <summary>The creator of the run-state row; <paramref name="Id"/> is null when the read gave none.</summary>
internal readonly record struct RunStateCreator(Guid? Id);

/// <summary>The two values of <c>sprk_sealcheck</c> and of <c>sprk_sealalert</c>.</summary>
internal enum RenewalYesNo
{
    No = 100000000,
    Yes = 100000001,
}
