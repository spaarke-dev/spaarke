using System.Globalization;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using NodaTime;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;

namespace Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck.Findings;

/// <summary>What the check knows of one right after it recorded it.</summary>
/// <param name="RightId">The right.</param>
/// <param name="Find">Gives what there is to show (<see cref="RenewalFindingLines"/>). Asked here, so that a fault of it is one of this step.</param>
/// <param name="Stored">What was stored of the right when its check began.</param>
/// <param name="Today">Today.</param>
internal sealed record RenewalFindingWork(Guid RightId, Func<IReadOnlyList<RenewalFindingLine>> Find, RenewalCheckRows Stored, LocalDate Today)
{
    /// <summary>A part of the right was not checked: no stored line goes away, and the Task is not completed.</summary>
    public bool NotChecked { get; init; }
}

/// <summary>
/// spaarke-rules-engine-r1 task 405m: keeps ONE ordinary Task for each IP right that lists what to check about its renewals. It makes it, brings its text up to date, opens it
/// again when it was closed and something is left, and closes it when nothing is left. Its text is fixed (<see cref="RenewalFindingText"/>).
/// </summary>
/// <remarks>
/// <para><b>When.</b> Only with <c>Rules:IpRenewals:Enabled</c>, and only when the sweep hands it over, which it does in mode Raise. Otherwise nothing is read or written.</para>
/// <para><b>Which Task.</b> Its id is computed from the right and a generation, and it holds a mark that says the same. It is written only when the stored id, the mark, this
/// application as its creator and the right all agree; any other row at that id is left alone and counted. No other event is ever read or written here.</para>
/// <para><b>What it is about.</b> The right, and nothing else: no matter and no project, on the create or later. Its due date is the day it was made or opened again.</para>
/// <para><b>A Task that a person cancelled,</b> or gave the status No Further Action, comes back only with something new: each line that was on it is quiet until its day
/// (<see cref="QuietUntil"/>), or until the date it shows is another one. The quiet time belongs to the right, the period and the member: another kind of finding, or another state of
/// the Task's seal, does not end it. A person who opens the Task again ends it. A Task that a person deleted is made once more, with the next generation.</para>
/// <para><b>Order.</b> The state <c>making</c> is stored before the create, before the Task is opened again and before a write that changes the assignee, so that a stop in between is
/// seen: the same Task is then found, or made with the same id, and a cancel after it is a new one. The lines that a write shows are stored before that write, so that a cancel
/// after it is about them; when the write is not done, the lines from before are stored again. Every write of the Task is conditional on the version it was read at. A fault is counted, never thrown, and the next pass tries again.</para>
/// <para><b>Assignee.</b> <see cref="RenewalFindingAssignee"/> is asked at each write of the Task and when the paralegal is another one. Only an assignee this class set is taken
/// away. No answer changes nothing.
/// Once a person cleared or changed the assignee, this class sets nobody on that Task again, also when the paralegal is another one, unless a stop came in between.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <c>IpCreatingActionWriter</c> (the create), <c>RightNotice</c> (a sealed engine Task) and
/// <c>RenewalCheckStore</c> (the memory). (2) Extension: the first two make rows that are never opened again or written to, and the third writes only its own table. (3) Cost of doing
/// nothing: what the check finds stays in its own table, where nobody who pays a renewal sees it.</para>
/// <para>Logs hold ids, codes and counts only (ADR-015). Enforced by <c>RenewalFindingTaskGuardTests</c>.</para>
/// </remarks>
internal sealed class RenewalFindingTasks
{
    internal const string Table = "sprk_event";
    internal const string NameColumn = "sprk_eventname";
    internal const string DescriptionColumn = "sprk_description";
    internal const string TypeColumn = "sprk_eventtype_ref";
    internal const string RightColumn = "sprk_regardingipright";
    internal const string AssignedToColumn = "sprk_assignedto";

    /// <summary>A line whose date is past, or this many days away or fewer, is quiet for the short time.</summary>
    internal const int SoonDays = RenewalFindingRow.DueSoonDays;

    internal const int QuietDaysSoon = 7;

    internal const int QuietDays = 14;

    /// <summary>What a read of the Task selects: all that says whose it is and how it stands. Never its text, which is written and not read.</summary>
    private static readonly string[] Columns = [.. RenewalTaskSealCheck.Columns, AssignedToColumn];

    private readonly IGenericEntityService _entities;
    private readonly RenewalCheckStore _store;
    private readonly RenewalFindingAssignee _assignee;
    private readonly IRecordOwnershipResolver _ownership;
    private readonly CoreAncestorAfterWriteRestamp _restamp;
    private readonly IpRenewalsOptions _renewals;
    private readonly TimeProvider _clock;
    private readonly ILogger<RenewalFindingTasks> _logger;

    public RenewalFindingTasks(
        IGenericEntityService entities, RenewalCheckStore store, RenewalFindingAssignee assignee, IRecordOwnershipResolver ownership, CoreAncestorAfterWriteRestamp restamp,
        IOptions<IpRenewalsOptions> renewals, TimeProvider clock, ILogger<RenewalFindingTasks> logger)
    {
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _assignee = assignee ?? throw new ArgumentNullException(nameof(assignee));
        _ownership = ownership ?? throw new ArgumentNullException(nameof(ownership));
        _restamp = restamp ?? throw new ArgumentNullException(nameof(restamp));
        _renewals = (renewals ?? throw new ArgumentNullException(nameof(renewals))).Value;
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>The switch the Tasks need beside the mode of the check.</summary>
    internal bool IsOn => _renewals.Enabled;

    /// <summary>The id of a right's Task. Generation 1, and one more each time a person deleted it.</summary>
    internal static Guid TaskIdOf(Guid rightId, int generation) =>
        RunRecorder.NameBasedId(string.Create(CultureInfo.InvariantCulture, $"renewal-check-finding-task|{rightId:D}|{generation}"));

    /// <summary>What the mark of every Task of the check starts with, and no other text in that column: the To Do generation leaves these Tasks out by it.</summary>
    internal const string MarkStart = "renewal-check|";

    /// <summary>The Task's own mark: the same two things in the text only the BFF writes.</summary>
    internal static string MarkOf(Guid rightId, int generation) => string.Create(CultureInfo.InvariantCulture, $"{MarkStart}{rightId:N}|{generation}");

    /// <summary>
    /// The day a line that was on a cancelled Task comes back: after <see cref="QuietDaysSoon"/> days when its date is past or soon, else after <see cref="QuietDays"/>, or earlier,
    /// on the day its date becomes soon.
    /// </summary>
    internal static LocalDate QuietUntil(LocalDate? shownDate, LocalDate cancelSeen)
    {
        if (shownDate is not { } date)
            return cancelSeen.PlusDays(QuietDays);
        return date <= cancelSeen.PlusDays(SoonDays) ? cancelSeen.PlusDays(QuietDaysSoon) : LocalDate.Min(cancelSeen.PlusDays(QuietDays), date.PlusDays(-SoonDays));
    }

    /// <summary>Brings the right's Task in line with what there is to show, and says what was done as counts. Only the caller's own cancellation is thrown.</summary>
    internal async Task<RenewalPassCounts> KeepAsync(RenewalFindingWork work, RenewalCheckTick tick, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(work);
        ArgumentNullException.ThrowIfNull(tick);
        if (!IsOn)
            return new RenewalPassCounts();

        var right = new RightTask(this, work, tick, ct);
        try
        {
            await right.KeepAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            right.NotDone(ex.GetType().Name);
        }

        return right.Counts;
    }

    /// <summary>The Task of one right as it was read.</summary>
    private sealed record TaskRow(Entity Row, string Version, int Status, Guid? AssignedTo);

    /// <summary>What to do with the assignee: <paramref name="Write"/> says whether, <paramref name="Contact"/> to whom.</summary>
    /// <param name="Asked">The contact the answer is about; null when there is no answer.</param>
    private sealed record Assignment(bool Write, Guid? Contact, Guid? Asked);

    /// <summary>The work on one right.</summary>
    private sealed class RightTask(RenewalFindingTasks keeper, RenewalFindingWork work, RenewalCheckTick tick, CancellationToken ct)
    {
        private readonly Guid _right = work.RightId;
        private readonly LocalDate _today = work.Today;
        private readonly CoreAncestorAfterWriteRestamp _restamp = keeper._restamp;
        private RenewalCheckRows? _rows = work.Stored;
        private IReadOnlyList<RenewalFindingLine> _lines = [];
        private RenewalFindingTaskRow _kept = null!;
        private IReadOnlyList<RenewalFindingLineRow> _quiet = [];
        private IReadOnlyList<RenewalFindingLine> _visible = [];

        internal RenewalPassCounts Counts { get; private set; } = new();

        internal void NotDone(string reason)
        {
            Counts = Counts with { FindingTasksNotDone = 1 };
            keeper._logger.LogWarning(RenewalCheckEvents.FindingTaskNotDone, "[RENEWAL-CHECK] The finding Task of right {RightId} is not up to date ({Reason}); the next pass tries again.", _right, reason);
        }

        internal async Task KeepAsync()
        {
            _lines = work.Find();
            if (work.Stored.FindingTask(_right) is { } kept)
                _kept = kept;
            else if (work.Stored.HasRowOf(RenewalCheckRowKind.FindingTask, _right))
            {
                NotOwn("row");
                return;
            }
            else if (_lines.Count == 0)
            {
                return;
            }
            else
            {
                _kept = new RenewalFindingTaskRow(TaskIdOf(_right, 1), 1, RenewalFindingTaskStates.Making);
            }

            if (_kept.TaskId != TaskIdOf(_right, _kept.Generation))
            {
                NotOwn("id");
                return;
            }

            Sort(work.Stored.FindingLines(_right));
            if (await ReadAsync().ConfigureAwait(false) is not { } row)
            {
                await NoTaskAsync().ConfigureAwait(false);
                return;
            }

            if (TaskOf(row) is not { } task)
            {
                NotOwn("task");
                return;
            }

            if (_kept.State == RenewalFindingTaskStates.Making)
                await AfterCreateAsync().ConfigureAwait(false); // Nothing says that the step after the create was reached.
            await WithTaskAsync(task).ConfigureAwait(false);
        }

        // ── The lines ──

        /// <summary>
        /// Which lines are quiet and which are to be on the Task. A quiet one that is not found any more stays until its day, and longer while the right was not checked. A date that is
        /// not known ends no quiet time.
        /// </summary>
        private void Sort(IReadOnlyList<RenewalFindingLineRow> stored)
        {
            _quiet = [.. stored.Where(l => l.IsQuiet && StaysQuiet(l, _lines.FirstOrDefault(n => n.Key == (l.Period, l.Member))))];
            var quiet = _quiet.Select(l => (l.Period, l.Member)).ToHashSet();
            _visible = [.. _lines.Where(l => !quiet.Contains(l.Key))];
            Counts = Counts with { FindingLinesQuiet = _lines.Count - _visible.Count };
        }

        private bool StaysQuiet(RenewalFindingLineRow line, RenewalFindingLine? now) =>
            (_today < line.QuietUntil || (now is null && work.NotChecked)) && !(now?.ShownDate is { } date && line.ShownDate is { } before && date != before);

        private IReadOnlyList<RenewalFindingLineRow> Shown() => [.. _quiet, .. _visible.Select(l => new RenewalFindingLineRow(l.Period, l.Member, l.ShownDate))];

        // ── The steps ──

        private async Task NoTaskAsync()
        {
            if (_visible.Count == 0)
            {
                await SaveAsync(_kept, _quiet).ConfigureAwait(false);
                return;
            }

            // Made once and not there: a person deleted it. The next one is another Task.
            if (_kept.State != RenewalFindingTaskStates.Making)
                _kept = new RenewalFindingTaskRow(TaskIdOf(_right, _kept.Generation + 1), _kept.Generation + 1, RenewalFindingTaskStates.Making);

            var text = RenewalFindingText.Of(_visible);
            var body = new Dictionary<string, object?>(StringComparer.Ordinal);
            EventStateColumns.AddStatus(body, EventStatusCode.Open);
            EventStateColumns.AddDueDate(body, _today.ToDateOnly(), rescheduledByContactId: null, keeper._clock.GetUtcNow());
            body.Remove(EventStateColumns.RescheduledDate); // A new Task was not moved.
            var row = new Entity(Table, _kept.TaskId)
            {
                [NameColumn] = RenewalFindingText.Title,
                [DescriptionColumn] = text,
                [TypeColumn] = new EntityReference("sprk_eventtype_ref", EventTypeRef.Task),
                [RightColumn] = new EntityReference(IpFamilyInvariant.RightTable, _right),
                [EngineEventColumns.ClosureGroup] = MarkOf(_right, _kept.Generation),
            };
            Put(row, body);

            var owner = await keeper._ownership.ResolveOwnerAsync(RecordOwnershipContext.ForChild(row), ct).ConfigureAwait(false);
            if (!owner.IsOwned)
            {
                Counts = Counts with { FindingTasksWithoutOwner = 1 };
                keeper._logger.LogWarning(RenewalCheckEvents.FindingTaskNotDone,
                    "[RENEWAL-CHECK] In the pass {PassId} the finding Task of right {RightId} was not made: no owner was given ({Reason}).",
                    RenewalCheckSweep.PassIdOf(tick.PassStartedOn), _right, owner.RefusalCode ?? "none");
                return;
            }

            owner.ApplyTo(row);
            var assign = await AssignmentAsync(current: null, isOwn: true, isWritten: true).ConfigureAwait(false);
            if (assign.Contact is { } contact)
                row[AssignedToColumn] = new EntityReference("contact", contact);

            _kept = _kept with { Asked = assign.Asked };
            if (!await SaveAsync(_kept, Shown()).ConfigureAwait(false))
                return;

            await keeper._entities.CreateAsync(row, ct).ConfigureAwait(false);
            await _restamp.RestampAfterCreateAsync(Table, row.Id, row.Attributes.Keys.ToArray(), keeper._logger, "[RENEWAL-CHECK] finding Task").ConfigureAwait(false);
            Counts = Counts with { FindingTasksMade = 1 };
            CountAssignee(assign.Contact);
            await SaveAsync(_kept with { State = RenewalFindingTaskStates.Made, TextHash = RenewalFindingText.HashOf(text), Assigned = assign.Contact }, Shown()).ConfigureAwait(false);
        }

        private async Task WithTaskAsync(TaskRow task)
        {
            var stored = work.Stored.FindingLines(_right);
            if (IsCancelled(task))
            {
                if (_kept.State != RenewalFindingTaskStates.Quieted)
                {
                    // The cancel is about the lines that were on the Task. It is kept first, so that a stop before the next write does not lose it.
                    var before = stored.Select(l => l.IsQuiet ? l : l with { QuietUntil = QuietUntil(l.ShownDate, _today) }).ToList();
                    Sort(before);
                    if (!await SaveAsync(_kept with { State = RenewalFindingTaskStates.Quieted }, _quiet).ConfigureAwait(false))
                        return;
                }

                if (_visible.Count == 0)
                    await SaveAsync(_kept, _quiet).ConfigureAwait(false);
                else
                    await WriteAsync(task, open: true).ConfigureAwait(false);
                return;
            }

            var isOpen = EventStatusCode.IsOpenWork(task.Status);
            if (isOpen && stored.Count > 0 && stored.All(l => l.IsQuiet))
            {
                // With every line quiet the check leaves the Task closed, so a person opened it. A right that was not checked now cannot say which lines are left: each one stays.
                Sort([]);
                if (work.NotChecked)
                {
                    _visible = RenewalFindingLines.InOrder(_visible.Concat(stored.Where(l => _visible.All(v => v.Key != (l.Period, l.Member)))
                        .Select(l => new RenewalFindingLine(l.Period, l.Member, l.ShownDate))));
                }
            }

            if (_visible.Count > 0)
            {
                await WriteAsync(task, open: !isOpen).ConfigureAwait(false);
                return;
            }

            if (isOpen && work.NotChecked)
            {
                CountAssignee(task.AssignedTo);
                return;
            }

            if (isOpen)
            {
                var body = new Dictionary<string, object?>(StringComparer.Ordinal);
                EventStateColumns.AddStatus(body, EventStatusCode.Completed);
                if (!await UpdateAsync(task, body).ConfigureAwait(false))
                    return;
                Counts = Counts with { FindingTasksClosed = 1 };
            }

            await SaveAsync(_kept with { State = RenewalFindingTaskStates.Made }, _quiet).ConfigureAwait(false);
        }

        /// <summary>A person ended the Task without doing what it asks.</summary>
        private static bool IsCancelled(TaskRow task) => task.Status is EventStatusCode.Cancelled or EventStatusCode.NoFurtherAction;

        /// <summary>The text, the assignee and, with <paramref name="open"/>, the open state and today as the due date, in one write; none when nothing of it differs.</summary>
        private async Task WriteAsync(TaskRow task, bool open)
        {
            var text = RenewalFindingText.Of(_visible);
            var hash = RenewalFindingText.HashOf(text);
            var body = new Dictionary<string, object?>(StringComparer.Ordinal);
            if (open)
                EventStateColumns.AddOpenedAgain(body, _today.ToDateOnly(), keeper._clock.GetUtcNow());
            if (open || hash != _kept.TextHash)
                body[DescriptionColumn] = text;

            // The check's own assignee, also when a stop kept it from being stored.
            var isOwn = task.AssignedTo == _kept.Assigned
                || (_kept.State == RenewalFindingTaskStates.Making && (task.AssignedTo is null || task.AssignedTo == _kept.Asked));
            var assign = await AssignmentAsync(task.AssignedTo, isOwn, isWritten: body.Count > 0).ConfigureAwait(false);
            if (assign.Write)
                body[AssignedToColumn] = assign.Contact is { } contact ? new EntityReference("contact", contact) : null;

            var (before, lines) = (_kept, IsCancelled(task) ? _quiet : work.Stored.FindingLines(_right));
            if (body.Count > 0)
            {
                // The Task shows these lines from this write on, so a cancel after it is about them. An assignee that a person set is not named as the check's own.
                var making = open || assign.Write ? _kept with { State = RenewalFindingTaskStates.Making, Asked = isOwn ? assign.Asked : null }
                    : _kept.State == RenewalFindingTaskStates.Quieted ? _kept with { State = RenewalFindingTaskStates.Made } // A person opened it: the next cancel is a new one.
                    : _kept;
                if (!await SaveAsync(making, Shown()).ConfigureAwait(false))
                    return;
                // On an open Task the state "making" stays when the assignee was in the write, as it can have been done although its answer was lost.
                if (!await UpdateShownAsync(task, body, !open && assign.Write ? making : before, lines).ConfigureAwait(false))
                    return;
                if (open)
                    Counts = Counts with { FindingTasksReopened = 1 };
            }

            CountAssignee(assign.Write ? assign.Contact : task.AssignedTo);
            var assigned = assign.Write ? assign.Contact : isOwn ? task.AssignedTo : _kept.Assigned;
            await SaveAsync(_kept with { State = RenewalFindingTaskStates.Made, TextHash = hash, Assigned = assigned, Asked = assign.Asked }, Shown()).ConfigureAwait(false);
        }

        /// <summary>The write of the Task after its lines were stored. When it is not done, <paramref name="before"/> and <paramref name="lines"/> are stored again: nobody saw the new lines.</summary>
        private async Task<bool> UpdateShownAsync(TaskRow task, Dictionary<string, object?> body, RenewalFindingTaskRow before, IReadOnlyList<RenewalFindingLineRow> lines)
        {
            var isDone = false;
            try
            {
                return isDone = await UpdateAsync(task, body).ConfigureAwait(false);
            }
            finally
            {
                if (!isDone)
                    await SaveAsync(before, lines, CancellationToken.None).ConfigureAwait(false); // also when the pass is being stopped
            }
        }

        // ── The assignee ──

        /// <param name="current">Who the Task is assigned to now.</param>
        /// <param name="isOwn">The check set that itself. When not, it stays.</param>
        /// <param name="isWritten">The Task is written anyway, so the question is asked again.</param>
        private async Task<Assignment> AssignmentAsync(Guid? current, bool isOwn, bool isWritten)
        {
            var paralegal = await keeper._assignee.ParalegalAsync(_right, ct).ConfigureAwait(false);
            if (!paralegal.IsKnown)
            {
                Counts = Counts with { FindingAssigneesNotAnswered = 1 };
                return new Assignment(false, null, null);
            }

            if (paralegal.Contact is not { } contact)
            {
                Counts = Counts with { FindingAssigneesNone = 1 };
                return new Assignment(isOwn && current is not null, null, null);
            }

            if (!isWritten && _kept.Asked == contact && _kept.State != RenewalFindingTaskStates.Making)
                return new Assignment(false, null, contact);

            switch (await keeper._assignee.MayReadAsync(contact, _right, ct).ConfigureAwait(false))
            {
                case true:
                    return new Assignment(isOwn && current != contact, contact, contact);
                case false:
                    Counts = Counts with { FindingAssigneesRefused = 1 };
                    return new Assignment(isOwn && current is not null, null, contact);
                default:
                    Counts = Counts with { FindingAssigneesNotAnswered = 1 };
                    return new Assignment(false, null, null);
            }
        }

        /// <summary>Counts the Task, which is open, when <paramref name="assignedTo"/> is nobody. That says how the Task stands, whoever left it so.</summary>
        private void CountAssignee(Guid? assignedTo) => Counts = Counts with { FindingTasksUnassigned = assignedTo is null ? 1 : 0 };

        // ── The Task and the memory ──

        /// <summary>The row at the Task's id, active or inactive; null when there is none.</summary>
        private async Task<Entity?> ReadAsync()
        {
            var query = new QueryExpression(Table) { ColumnSet = new ColumnSet(Columns), TopCount = 1 };
            query.Criteria.AddCondition("sprk_eventid", ConditionOperator.Equal, _kept.TaskId);
            var found = await keeper._entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false) ?? throw new InvalidOperationException("The read of the finding Task returned no collection.");
            return found.Entities.SingleOrDefault();
        }

        /// <summary>The row as the right's own Task; null when the mark, the creator or the right says otherwise.</summary>
        private TaskRow? TaskOf(Entity row) =>
            row.Id == _kept.TaskId && tick.Seal.Ask(row).AppCreated && row.GetAttributeValue<string>(EngineEventColumns.ClosureGroup) == MarkOf(_right, _kept.Generation)
            && row.GetAttributeValue<EntityReference>(RightColumn)?.Id == _right
                ? new TaskRow(row, VersionOf(row), StatusOf(row), row.GetAttributeValue<EntityReference>(AssignedToColumn)?.Id)
                : null;

        private static int StatusOf(Entity row) =>
            row.GetAttributeValue<OptionSetValue>(EventStateColumns.StatusCode)?.Value ?? throw new InvalidOperationException("The finding Task was read without its status.");

        private static string VersionOf(Entity row) =>
            row.GetAttributeValue<long?>(RunRecorder.VersionNumberColumn)?.ToString(CultureInfo.InvariantCulture) ?? throw new InvalidOperationException("The finding Task was read without its version.");

        /// <summary>Writes the Task when it is still at the version it was read at. False: it is not, and nothing was written.</summary>
        private async Task<bool> UpdateAsync(TaskRow task, Dictionary<string, object?> body)
        {
            var target = new Entity(Table, _kept.TaskId) { RowVersion = task.Version };
            Put(target, body);
            try
            {
                await keeper._entities.ExecuteTransactionAsync([new UpdateRequest { Target = target, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches }], ct).ConfigureAwait(false);
                return true;
            }
            catch (Exception ex) when (DataverseConcurrencyFault.IsVersionMismatch(ex))
            {
                NotDone("version");
                return false;
            }
        }

        private Task AfterCreateAsync() =>
            _restamp.RestampAfterCreateAsync(Table, _kept.TaskId, [RightColumn], keeper._logger, "[RENEWAL-CHECK] finding Task");

        /// <summary>Stores the Task's row and its lines. The first write uses what the check read of the right; a later one reads it again. False: it was not kept.</summary>
        private Task<bool> SaveAsync(RenewalFindingTaskRow task, IReadOnlyList<RenewalFindingLineRow> lines) => SaveAsync(task, lines, ct);

        private async Task<bool> SaveAsync(RenewalFindingTaskRow task, IReadOnlyList<RenewalFindingLineRow> lines, CancellationToken stop)
        {
            var rows = _rows ?? await keeper._store.ReadAsync([_right], tick.Identity, stop).ConfigureAwait(false);
            var write = await keeper._store.RecordFindingTaskAsync(_right, task, lines, rows, tick.Identity, stop).ConfigureAwait(false);
            if (!write.IsKept)
            {
                NotDone(write.Outcome.ToString());
                return false;
            }

            Counts = Counts with { RowsReplaced = Counts.RowsReplaced + write.Replaced.Count };
            if (write.Outcome != RenewalWriteOutcome.Unchanged)
                _rows = null;
            _kept = task;
            return true;
        }

        private void NotOwn(string what)
        {
            Counts = Counts with { FindingTasksNotOwn = 1 };
            keeper._logger.LogWarning(RenewalCheckEvents.FindingTaskNotOwn, "[RENEWAL-CHECK] What is at the finding Task of right {RightId} is not the check's own ({What}); nothing was written.", _right, what);
        }

        /// <summary>The columns of <see cref="EventStateColumns"/> in the form the SDK takes.</summary>
        private static void Put(Entity row, Dictionary<string, object?> body)
        {
            foreach (var (column, value) in body)
            {
                if (column == EventStateColumns.RescheduledByBind)
                {
                    row[UndoService.RescheduledByColumn] = value;
                    continue;
                }

                row[column] = (column, value) switch
                {
                    (EventStateColumns.StatusCode or EventStateColumns.StateCode, int option) => new OptionSetValue(option),
                    (EventStateColumns.RescheduledDate, string instant) => DateTime.Parse(instant, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal),
                    (EventStateColumns.DueDate, string date) => DateTime.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture),
                    _ => value,
                };
            }
        }
    }
}
