using System.Data;
using System.Globalization;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using NodaTime;
using NodaTime.Text;
using Spaarke.Dataverse;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Notifications;

namespace Sprk.Bff.Api.Services.Rules.Evaluation;

/// <summary>
/// One close of a Task at which the person left out Tasks of the Action the close records (task 408b-2). Ids, codes and dates only: the reasons are in the secured column of the same row.
/// </summary>
public sealed record RunCloseChoice
{
    /// <summary>The id of the close, made by the server. The closed Task names it too (<c>FieldProvenanceEntry.CloseId</c>, and its run id).</summary>
    public Guid CloseId { get; init; }

    /// <summary>The Task that was closed.</summary>
    public Guid TaskId { get; init; }

    /// <summary>The source Action of that Task.</summary>
    public Guid SourceActionId { get; init; }

    /// <summary>The outcome's catalog name.</summary>
    public string Outcome { get; init; } = string.Empty;

    /// <summary>The day of the close, <c>yyyy-MM-dd</c>.</summary>
    public string ClosedOn { get; init; } = string.Empty;

    /// <summary>The person (<c>systemuser</c>) who closed the Task and chose.</summary>
    public Guid ClosedBy { get; init; }

    /// <summary>When the person chose, ISO 8601 UTC.</summary>
    public string ChosenAt { get; init; } = string.Empty;

    /// <summary>The id the plan was made with, because the completion Action does not exist yet. No row has it.</summary>
    public Guid PlannedActionId { get; init; }

    /// <summary>The Tasks left out, with the block ids of <see cref="PlannedActionId"/>. Never empty.</summary>
    public IReadOnlyList<RunLeftOutTask> Tasks { get; init; } = [];

    /// <summary>True once the evaluation of the completion Action was submitted. Never written before that.</summary>
    public bool Started { get; init; }

    /// <summary>How often the finisher tried.</summary>
    public int Tries { get; init; }

    /// <summary>Why nothing more is done by this record, or why the choice was not used (a stable code); null otherwise.</summary>
    public string? Ended { get; init; }

    /// <summary>Whether a docketing administrator has to look at it.</summary>
    public bool Listed { get; init; }
}

/// <summary>A trusted close record as it was read, and the row version its next write is conditional on.</summary>
internal sealed record StoredCloseChoice(RulesRunState State, string RowVersion)
{
    /// <summary>The close and what was left out.</summary>
    internal RunCloseChoice Choice => State.CloseChoice!;

    /// <summary>The right.</summary>
    internal Guid RightId => State.RightId;

    /// <summary>The type of the completion Action.</summary>
    internal string ActionTypeCode => State.ActionTypeCode!;

    /// <summary>Whether the close was written. An open record says nothing about any Task.</summary>
    internal bool IsClosed => State.Status == RulesRunStatus.Completed;
}

/// <summary>What a read of a close record says; the outcomes are those of an Action's choice. <paramref name="Found"/> is set only for <see cref="TaskChoiceReadOutcome.Choice"/>.</summary>
internal readonly record struct CloseChoiceAnswer(TaskChoiceReadOutcome Outcome, StoredCloseChoice? Found = null);

/// <summary>What opening a close record did. <paramref name="Opened"/> is set only for <see cref="TaskChoiceWriteOutcome.Stored"/>.</summary>
internal readonly record struct CloseChoiceOpened(TaskChoiceWriteOutcome Outcome, StoredCloseChoice? Opened = null);

/// <summary>The close records of one query. <paramref name="LeftOut"/>: there are others, or some that cannot be used.</summary>
internal sealed record CloseChoicePage(IReadOnlyList<StoredCloseChoice> Closes, bool LeftOut);

/// <summary>What is not usable among the close records that count for a start of the daily renewal check (task 405o). Ids and counts only.</summary>
/// <param name="NotTrusted">The records that are not trusted, each with the right it names.</param>
/// <param name="NotRead">The records that cannot be read, so that their right is not known.</param>
/// <param name="Read">How many records were read.</param>
/// <param name="More">There are more than that.</param>
internal sealed record CloseChoiceLook(IReadOnlyList<(Guid RecordId, Guid RightId)> NotTrusted, IReadOnlyList<Guid> NotRead, int Read, bool More)
{
    /// <summary>Whether a person has to look at them.</summary>
    internal bool IsNeeded => NotTrusted.Count > 0 || NotRead.Count > 0 || More;
}

/// <summary>
/// The record of a close with a list (spaarke-rules-engine-r1 task 408b-2): one row of the rules run kind per close, opened before the Task is closed and completed in the close's own transaction.
/// It keeps what the person left out until the completion Action has its own choice row (<see cref="RecordTaskChoiceOfActionAsync"/>).
/// </summary>
/// <remarks>
/// <para><b>Key.</b> The close id alone (<see cref="CloseChoiceRunIdFor"/>). So a Task that is closed twice has two records, also on one day, and a Completed one is never rewritten for another
/// close. The document names no source Action in <see cref="RulesRunState.ActionEventId"/>, so <see cref="FindRunsOfActionAsync"/> and every reader of an Action's runs never meets one.</para>
/// <para><b>What is written later.</b> Only <see cref="RunCloseChoice.Started"/>, <see cref="RunCloseChoice.Tries"/>, <see cref="RunCloseChoice.Ended"/> and <see cref="RunCloseChoice.Listed"/>
/// (<see cref="WriteCloseChoiceAsync"/>), each time over the row that was read. An open record is of a close that was not written; nothing uses it.</para>
/// <para><b>Error code column.</b> It repeats how the record stands, so that a query finds the ones that wait and the ones on the list. The document decides.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: the closure record (task 405b), one per Task, which IP reads as proof that a period was paid; and the choice row,
/// which needs its Action. (2) Extension: one more optional member of <see cref="RulesRunState"/> and one more key of the same table; the closure record's own rule (one per Task, read by others)
/// stays as it is. (3) Cost of doing nothing: what a person left out is lost when the process ends between the close and the completion Action.</para>
/// </remarks>
public partial class RunRecorder
{
    /// <summary>The name prefix of a close record; the close id follows.</summary>
    internal const string CloseChoiceNamePrefix = "Rules close with list ";

    /// <summary>The start of the pass key of a close record: reserved, never an evaluation's.</summary>
    internal const string CloseChoicePassKeyPrefix = "close-choice|";

    /// <summary>In the error code column: the close is written and its completion Action is not submitted yet.</summary>
    internal const string CloseChoiceWaitingCode = "rules.close_list.waiting";

    /// <summary>In the error code column: a docketing administrator has to look at it.</summary>
    internal const string CloseChoiceListedCode = "rules.close_list.listed";

    /// <summary>The id of the record of the close <paramref name="closeId"/>.</summary>
    internal static Guid CloseChoiceRunIdFor(Guid closeId) => RunIdFor(Guid.Empty, Guid.Empty, CloseChoicePassKey(closeId));

    private static string CloseChoicePassKey(Guid closeId) => $"{CloseChoicePassKeyPrefix}{closeId:N}";

    /// <summary>Whether an owner is decided now for the record that <see cref="OpenCloseChoiceAsync"/> would store. Writes nothing.</summary>
    internal async Task<bool> CloseChoiceHasOwnerAsync(Guid sourceActionId, CancellationToken ct) =>
        await CloseChoiceOwnerAsync(sourceActionId, ct).ConfigureAwait(false) is { IsOwned: true, OwningTeamId: not null };

    private Task<RecordOwnerResolution> CloseChoiceOwnerAsync(Guid sourceActionId, CancellationToken ct) =>
        _owners.ResolveOwnerAsync(RecordOwnershipContext.ContentOf(ActionEntity, sourceActionId), ct);

    /// <summary>
    /// Opens the record of a close that is about to be made. Its owner is the team that owns what belongs to the source Action, which is the team the completion Action gets; without one nothing
    /// is written. Never throws but for the caller's own cancellation.
    /// </summary>
    /// <param name="choice">The close: everything but the Tasks and the moment, which are set here.</param>
    /// <param name="rightId">The right.</param>
    /// <param name="actionTypeCode">The type of the completion Action.</param>
    /// <param name="entries">The Tasks left out, as the plan with <see cref="RunCloseChoice.PlannedActionId"/> has them.</param>
    /// <param name="ct">The cancellation token.</param>
    internal virtual async Task<CloseChoiceOpened> OpenCloseChoiceAsync(
        RunCloseChoice choice, Guid rightId, string actionTypeCode, IReadOnlyList<TaskChoiceEntry> entries, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(choice);
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentException.ThrowIfNullOrWhiteSpace(actionTypeCode);

        var runId = CloseChoiceRunIdFor(choice.CloseId);
        var now = RulesRunState.FormatInstant(Instant.FromDateTimeOffset(_time.GetUtcNow()));
        var state = new RulesRunState
        {
            RunId = runId,
            RightId = rightId,
            PassKey = CloseChoicePassKey(choice.CloseId),
            ActionTypeCode = actionTypeCode,
            EvaluatedAt = now,
            Status = RulesRunStatus.InProgress,
            CloseChoice = choice with { ChosenAt = now, Tasks = entries.Select(LeftOutTaskOf).ToList(), Started = false, Tries = 0, Ended = null, Listed = false },
        };
        if (!IsCloseChoice(runId, state) || entries.Any(entry => entry.Reason is not null && string.IsNullOrWhiteSpace(entry.Reason)))
            throw new ArgumentException("The close is not complete, or an entry is not one its plan can give.", nameof(choice));

        // With room for what is written later, and the Action's own row has to hold the Tasks too.
        var full = RulesRunState.TryParse(state.Serialize())!;
        full.CloseChoice = state.CloseChoice! with { Started = false, Tries = int.MaxValue, Ended = new string('x', 100), Listed = false };
        if (full.Serialize().Length > RulesRunState.MaxLength || !TaskChoiceFits(choice.PlannedActionId, rightId, actionTypeCode, choice.ClosedBy, entries))
        {
            _logger.LogWarning("[RULES-CHOICE] close {CloseId}: {Count} left-out Task(s) do not fit one row; nothing was stored.", choice.CloseId, entries.Count);
            return new CloseChoiceOpened(TaskChoiceWriteOutcome.TooLarge);
        }

        try
        {
            var owner = await CloseChoiceOwnerAsync(choice.SourceActionId, ct).ConfigureAwait(false);
            if (owner is not { IsOwned: true, OwningTeamId: { } team })
            {
                _logger.LogWarning("[RULES-CHOICE] close {CloseId}: no owner team is decided ({ReasonCode}); nothing was stored.", choice.CloseId, owner.RefusalCode ?? owner.Outcome.ToString());
                return new CloseChoiceOpened(TaskChoiceWriteOutcome.OwnerUndecided);
            }

            if (entries.Any(entry => entry.Reason is not null) && !await CanKeepReasonsAsync(ct).ConfigureAwait(false))
            {
                _logger.LogError("[RULES-CHOICE] close {CloseId}: {Table}.{Column} is missing or not field-secured; nothing was stored.", choice.CloseId, RunEntity, TaskChoiceReasons.Column);
                return new CloseChoiceOpened(TaskChoiceWriteOutcome.Unavailable);
            }

            var row = new Entity(RunEntity, runId)
            {
                [JobTypeColumn] = new OptionSetValue((int)ProcessingJobType.RulesEvaluation),
                ["ownerid"] = new EntityReference("team", team),
            };
            FillNewRow(row, state, $"{CloseChoiceNamePrefix}{choice.CloseId:N}", choice.CloseId.ToString("N"));
            if (TaskChoiceReasons.TextOf(entries) is { } reasons)
                row[TaskChoiceReasons.Column] = reasons;
            await _entities.CreateAsync(row, ct).ConfigureAwait(false);

            // Read back for its row version, which the close's transaction is conditional on.
            var there = await ReadCloseChoiceAsync(choice.CloseId, ct).ConfigureAwait(false);
            return there.Found is { IsClosed: false } opened
                ? new CloseChoiceOpened(TaskChoiceWriteOutcome.Stored, opened)
                : new CloseChoiceOpened(TaskChoiceWriteOutcome.Unavailable);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-CHOICE] close {CloseId}: its record could not be opened ({ExceptionType}).", choice.CloseId, ex.GetType().Name);
            return new CloseChoiceOpened(TaskChoiceWriteOutcome.Unavailable);
        }
    }

    /// <summary>
    /// The write that makes an open record the one of a close that is written: it belongs in the close's own transaction (<see cref="IsClosureCompletion"/>) and applies only while the row is as it
    /// was read.
    /// </summary>
    /// <exception cref="ArgumentException">The record is Completed: it is never rewritten for another close.</exception>
    internal virtual UpdateRequest CloseChoiceCompletion(StoredCloseChoice opened)
    {
        ArgumentNullException.ThrowIfNull(opened);
        if (opened.IsClosed)
            throw new ArgumentException("Only an open record is completed with a close.", nameof(opened));
        return (UpdateRequest)DataverseServiceClientImpl.BuildBulkUpdateTransaction(
            RunEntity, [(opened.State.RunId, CloseChoiceFields(opened, opened.Choice))], [long.Parse(opened.RowVersion, NumberStyles.None, CultureInfo.InvariantCulture)]).Requests[0];
    }

    /// <summary>
    /// The record of the close <paramref name="closeId"/>. "None" is only Dataverse's own answer that there is no row. Never throws but for the caller's own cancellation.
    /// </summary>
    internal virtual async Task<CloseChoiceAnswer> ReadCloseChoiceAsync(Guid closeId, CancellationToken ct)
    {
        var runId = CloseChoiceRunIdFor(closeId);
        try
        {
            var app = await _entities.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
            if (app == Guid.Empty)
                return new CloseChoiceAnswer(TaskChoiceReadOutcome.Unavailable);
            var row = await _entities.RetrieveAsync(RunEntity, runId, ReadColumns, ct).ConfigureAwait(false);
            var answer = row is null ? new CloseChoiceAnswer(TaskChoiceReadOutcome.Unavailable) : CloseChoiceOf(runId, row, app);
            if (answer.Outcome != TaskChoiceReadOutcome.Choice)
                _logger.LogWarning("[RULES-CHOICE] close {CloseId}: its record is not used ({Outcome}).", closeId, answer.Outcome);
            return answer;
        }
        catch (Exception ex) when (RecordContainerResolver.IsRecordNotFoundInChain(ex))
        {
            return new CloseChoiceAnswer(TaskChoiceReadOutcome.None);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-CHOICE] close {CloseId}: its record could not be read ({ExceptionType}).", closeId, ex.GetType().Name);
            return new CloseChoiceAnswer(TaskChoiceReadOutcome.Unavailable);
        }
    }

    /// <summary>
    /// Writes the choice row of <paramref name="actionId"/>, the completion Action of the close, from the close's record: the same person, moment and Tasks, with the reasons copied in the same
    /// create. The owner is decided from the Action as it is now. Reasons that were given and cannot be read are <see cref="TaskChoiceWriteOutcome.Unavailable"/>, and then nothing is written.
    /// </summary>
    internal virtual async Task<TaskChoiceWriteOutcome> RecordTaskChoiceOfCloseAsync(StoredCloseChoice close, Guid actionId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(close);
        string? reasons = null;
        if (close.Choice.Tasks.Any(task => task.HasReason))
        {
            try
            {
                reasons = (await _entities.RetrieveAsync(RunEntity, close.State.RunId, [TaskChoiceReasons.Column], ct).ConfigureAwait(false)).GetAttributeValue<string>(TaskChoiceReasons.Column);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogWarning("[RULES-CHOICE] close {CloseId}: its reasons could not be read ({ExceptionType}); no choice row.", close.Choice.CloseId, ex.GetType().Name);
                return TaskChoiceWriteOutcome.Unavailable;
            }
        }

        var entries = new List<TaskChoiceEntry>();
        foreach (var task in close.Choice.Tasks)
        {
            var reason = task.HasReason ? TaskChoiceReasons.ReasonOf(reasons, task) : null;
            if (task.HasReason && reason is null)
            {
                _logger.LogError("[RULES-CHOICE] close {CloseId}: a reason that was given cannot be read back; no choice row.", close.Choice.CloseId);
                return TaskChoiceWriteOutcome.Unavailable;
            }

            entries.Add(OfAction(task, close.Choice.PlannedActionId, actionId) with { Reason = reason });
        }

        return await RecordTaskChoiceOfActionAsync(actionId, close.RightId, close.ActionTypeCode, close.Choice.ClosedBy, entries, ct,
            InstantPattern.ExtendedIso.Parse(close.Choice.ChosenAt).GetValueOrThrow()).ConfigureAwait(false);
    }

    /// <summary>
    /// The entry for <paramref name="actionId"/> of a Task that was planned with <paramref name="plannedActionId"/>. The one function that translates: a block id holds the id of its Action, and
    /// nothing else of an entry does. A Task added to an earlier block has that block's id, which stays.
    /// </summary>
    internal static TaskChoiceEntry OfAction(RunLeftOutTask task, Guid plannedActionId, Guid actionId)
    {
        ArgumentNullException.ThrowIfNull(task);
        string BlockOf(Guid id) => BlockKeys.BlockId(id.ToString("D", CultureInfo.InvariantCulture), task.RuleKey, task.RuleVersion);
        return new TaskChoiceEntry
        {
            RuleKey = task.RuleKey,
            RuleVersion = task.RuleVersion,
            BlockId = string.Equals(task.BlockId, BlockOf(plannedActionId), StringComparison.Ordinal) ? BlockOf(actionId) : task.BlockId,
            MemberKey = task.MemberKey,
            RightId = task.RightId.ToString("D", CultureInfo.InvariantCulture),
            SeenDueDate = LocalDatePattern.Iso.Parse(task.SeenDueDate).GetValueOrThrow(),
        };
    }

    /// <summary>
    /// Stores <paramref name="change"/> in a Completed record over the row that was read; the record as it is then, or null when somebody wrote it in between or it is gone. A fault is thrown.
    /// </summary>
    /// <exception cref="ArgumentException">The record is open, or the change is about more than how it stands.</exception>
    internal virtual async Task<StoredCloseChoice?> WriteCloseChoiceAsync(StoredCloseChoice read, Func<RunCloseChoice, RunCloseChoice> change, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(change);
        var next = change(read.Choice);
        if (!read.IsClosed || next with { Started = read.Choice.Started, Tries = read.Choice.Tries, Ended = read.Choice.Ended, Listed = read.Choice.Listed } != read.Choice)
            throw new ArgumentException("Only how a Completed record stands is changed.", nameof(change));
        if (next == read.Choice)
            return read;

        try
        {
            await _entities.UpdateIfRowVersionMatchesAsync(RunEntity, read.State.RunId, read.RowVersion, CloseChoiceFields(read, next), ct).ConfigureAwait(false);
        }
        catch (DBConcurrencyException)
        {
            return null;
        }
        catch (Exception ex) when (RecordContainerResolver.IsRecordNotFoundInChain(ex))
        {
            return null;
        }

        return (await ReadCloseChoiceAsync(read.Choice.CloseId, ct).ConfigureAwait(false)).Found;
    }

    /// <summary>
    /// The closes whose completion Action is not submitted yet and whose record nobody wrote since <paramref name="before"/>, those written longest ago first, at most <paramref name="most"/>. A
    /// fault and an answer that is not whole are thrown, never "none".
    /// </summary>
    internal virtual async Task<CloseChoicePage> CloseChoicesToFinishAsync(DateTimeOffset before, int most, CancellationToken ct)
    {
        var app = await OwnIdentityAsync(ct).ConfigureAwait(false);

        // One row more than is used, so that "there are others" is known.
        var query = CloseChoiceRowsIn(CloseChoiceWaitingCode, app, most + 1);
        query.Criteria.AddCondition(ModifiedOnColumn, ConditionOperator.LessThan, before.UtcDateTime);
        query.AddOrder(ModifiedOnColumn, OrderType.Ascending);
        var rows = await RowsAsync(query, ct).ConfigureAwait(false);
        return await CloseChoicesAsync(rows.Take(most), rows.Count > most, app, ct).ConfigureAwait(false);
    }

    /// <summary>The records a docketing administrator has to look at (<see cref="ListedRowsAsync"/>). A fault, and an answer that is not whole, are thrown.</summary>
    internal virtual async Task<CloseChoicePage> CloseChoiceCasesAsync(CancellationToken ct)
    {
        var app = await OwnIdentityAsync(ct).ConfigureAwait(false);
        var (rows, more) = await ListedRowsAsync(most => CloseChoiceRowsIn(CloseChoiceListedCode, app, most), ct).ConfigureAwait(false);

        // One under another name may have been listed, so the answer says that there may be more.
        var others = more || (await RenamedCloseChoiceRowsAsync(app, ct).ConfigureAwait(false)).Count > 0;
        return await CloseChoicesAsync(rows, others, app, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Whether a close left out Tasks of an Action of the type <paramref name="actionTypeCode"/> on the right, and its choice has not been used yet (task 405o):
    /// <see cref="TaskChoiceReadOutcome.Choice"/> when one has, whether it is finished by itself or listed for an administrator; <see cref="TaskChoiceReadOutcome.None"/> when none has. A fault is
    /// thrown.
    /// </summary>
    /// <remarks>
    /// <para>The answer is about the one right. A record that is not trusted, because somebody else changed it or it is not as this recorder writes one, counts for the right it names and for no
    /// other: <see cref="TaskChoiceReadOutcome.NotTrusted"/>, whatever it says of itself, finished or not, and of whichever type.</para>
    /// <para>A record that cannot be read at all names no right. While there is one the answer is <see cref="TaskChoiceReadOutcome.Unavailable"/> for every right, as it is when there are more
    /// records than are read for one answer. Both are logged as errors.</para>
    /// <para>All of them are found by one query, a page after the other by id, so a record that changes how it stands while they are read is not passed over. A record that somebody else gave
    /// another name is found by a query of its own (<see cref="RenamedCloseChoiceRowsAsync"/>) and counts like any other that somebody else changed.</para>
    /// </remarks>
    internal virtual async Task<TaskChoiceReadOutcome> CloseChoiceToComeAsync(Guid rightId, string actionTypeCode, CancellationToken ct)
    {
        var (usable, look) = await CloseChoicesToComeAsync(ct).ConfigureAwait(false);
        var notTrusted = look.NotTrusted.Count(record => record.RightId == rightId);
        if (notTrusted > 0 || look.NotRead.Count > 0 || look.More)
        {
            _logger.LogError("[RULES-CHOICE] right {RightId}: {NotTrusted} close record(s) of it are not trusted; of all rights {NotRead} cannot be read, and there are more than were read: {More}.",
                rightId, notTrusted, look.NotRead.Count, look.More);
        }

        return notTrusted > 0 ? TaskChoiceReadOutcome.NotTrusted
            : usable.Any(close => close.RightId == rightId && !close.Choice.Started && string.Equals(close.ActionTypeCode, actionTypeCode, StringComparison.Ordinal)) ? TaskChoiceReadOutcome.Choice
            : look.NotRead.Count > 0 || look.More ? TaskChoiceReadOutcome.Unavailable
            : TaskChoiceReadOutcome.None;
    }

    /// <summary>
    /// The close records that <see cref="CloseChoiceToComeAsync"/> cannot use, of all rights (task 405o): the same records, read and sorted in the same way, so what is shown to an administrator is
    /// what holds a start. A fault is thrown.
    /// </summary>
    internal async Task<CloseChoiceLook> LookAtCloseChoicesAsync(CancellationToken ct) => (await CloseChoicesToComeAsync(ct).ConfigureAwait(false)).Look;

    /// <summary>
    /// The records that wait, are listed or were changed by somebody else: the usable ones, and what is not usable. At most <see cref="MaxListedCloses"/> of them, and every one that has another
    /// name.
    /// </summary>
    private async Task<(IReadOnlyList<StoredCloseChoice> Usable, CloseChoiceLook Look)> CloseChoicesToComeAsync(CancellationToken ct)
    {
        var app = await OwnIdentityAsync(ct).ConfigureAwait(false);
        var (rows, more) = await ListedRowsAsync(most => CloseChoiceRowsToCome(app, most), ct).ConfigureAwait(false);
        if (more)
        {
            // As many as are read: whether there is one more is asked, because then nobody knows whose it is.
            var next = CloseChoiceRowsToCome(app, 1);
            next.Criteria.AddCondition(RunIdColumn, ConditionOperator.GreaterThan, rows[^1].Id);
            more = (await RowsAsync(next, ct).ConfigureAwait(false)).Count > 0;
        }

        var (usable, notTrusted, notRead) = (new List<StoredCloseChoice>(), new List<(Guid, Guid)>(), new List<Guid>());
        foreach (var row in rows.Concat(await RenamedCloseChoiceRowsAsync(app, ct).ConfigureAwait(false)))
        {
            if (CloseChoiceOf(row.Id, row, app).Found is { IsClosed: true } close)
                usable.Add(close);
            else if (RulesRunState.TryParse(row.GetAttributeValue<string>(ResultColumn))?.RightId is { } named && named != Guid.Empty)
                notTrusted.Add((row.Id, named));
            else
                notRead.Add(row.Id);
        }

        return (usable, new CloseChoiceLook(notTrusted, notRead, rows.Count, more));
    }

    /// <summary>The records that wait or are listed, and every one that somebody else changed, whatever it says.</summary>
    private static QueryExpression CloseChoiceRowsToCome(Guid app, int most)
    {
        var query = CloseChoiceRowsCreatedBy(app, most);
        var which = query.Criteria.AddFilter(LogicalOperator.Or);
        which.AddCondition(ErrorCodeColumn, ConditionOperator.In, CloseChoiceWaitingCode, CloseChoiceListedCode);
        which.AddCondition(ModifiedByColumn, ConditionOperator.NotEqual, app);
        which.AddCondition(ModifiedOnBehalfByColumn, ConditionOperator.NotNull);
        return query;
    }

    /// <summary>
    /// The close records that somebody else changed and whose name is not the one of a close record (task 405o), each known by what it is (<see cref="IsCloseChoiceRow"/>). Every run row that
    /// somebody else changed is asked, a page after the other by id; the others among them are not kept and not counted. A fault is thrown.
    /// </summary>
    private async Task<IReadOnlyList<Entity>> RenamedCloseChoiceRowsAsync(Guid app, CancellationToken ct)
    {
        var found = new List<Entity>();
        Guid? after = null;
        do
        {
            var query = RunRowsCreatedBy(app, MaxCloseFinishRows);
            query.ColumnSet.AddColumn(CorrelationColumn);
            var name = query.Criteria.AddFilter(LogicalOperator.Or);
            name.AddCondition(NameColumn, ConditionOperator.DoesNotBeginWith, CloseChoiceNamePrefix);
            name.AddCondition(NameColumn, ConditionOperator.Null);
            var changed = query.Criteria.AddFilter(LogicalOperator.Or);
            changed.AddCondition(ModifiedByColumn, ConditionOperator.NotEqual, app);
            changed.AddCondition(ModifiedOnBehalfByColumn, ConditionOperator.NotNull);
            if (after is { } last)
                query.Criteria.AddCondition(RunIdColumn, ConditionOperator.GreaterThan, last);
            query.AddOrder(RunIdColumn, OrderType.Ascending);
            var page = await RowsAsync(query, ct).ConfigureAwait(false);
            found.AddRange(page.Where(IsCloseChoiceRow));
            after = page.Count < MaxCloseFinishRows ? null : page[^1].Id;
        }
        while (after is not null);

        return found;
    }

    /// <summary>
    /// Whether a run row is a close record, whatever its name: its id is the one of the close in its correlation id column, or its document holds the choice of a close. No other run row has either.
    /// scripts/rules/Save-CloseRecord.ps1 asks the same.
    /// </summary>
    private static bool IsCloseChoiceRow(Entity row) =>
        Guid.TryParse(row.GetAttributeValue<string>(CorrelationColumn), out var closeId) && row.Id == CloseChoiceRunIdFor(closeId)
        || RulesRunState.TryParse(row.GetAttributeValue<string>(ResultColumn)) is { CloseChoice: not null };

    private static QueryExpression CloseChoiceRowsIn(string code, Guid app, int most)
    {
        var query = CloseChoiceRowsCreatedBy(app, most);
        query.Criteria.AddCondition(ErrorCodeColumn, ConditionOperator.Equal, code);
        query.Criteria.AddCondition(ModifiedByColumn, ConditionOperator.Equal, app);
        query.Criteria.AddCondition(ModifiedOnBehalfByColumn, ConditionOperator.Null);
        return query;
    }

    private async Task<CloseChoicePage> CloseChoicesAsync(IEnumerable<Entity> rows, bool more, Guid app, CancellationToken ct)
    {
        var answers = rows.Select(row => CloseChoiceOf(row.Id, row, app)).ToList();
        var used = answers.Select(answer => answer.Found).OfType<StoredCloseChoice>().Where(found => found.IsClosed).ToList();

        // A record that somebody else changed is in no query of a state, and what it says is not known.
        var changed = CloseChoiceRowsCreatedBy(app, 1);
        var other = changed.Criteria.AddFilter(LogicalOperator.Or);
        other.AddCondition(ModifiedByColumn, ConditionOperator.NotEqual, app);
        other.AddCondition(ModifiedOnBehalfByColumn, ConditionOperator.NotNull);
        var changedRows = await RowsAsync(changed, ct).ConfigureAwait(false);
        if (used.Count < answers.Count || changedRows.Count > 0)
            _logger.LogError("[RULES-CHOICE] {Count} close record(s) of one read are not used, or another record was changed by somebody else: {Changed}.", answers.Count - used.Count, changedRows.Count > 0);
        return new CloseChoicePage(used, more || used.Count < answers.Count || changedRows.Count > 0);
    }

    private static QueryExpression CloseChoiceRowsCreatedBy(Guid app, int most)
    {
        var query = RunRowsCreatedBy(app, most);
        query.Criteria.AddCondition(NameColumn, ConditionOperator.BeginsWith, CloseChoiceNamePrefix);
        return query;
    }

    private static QueryExpression RunRowsCreatedBy(Guid app, int most)
    {
        var query = new QueryExpression(RunEntity) { ColumnSet = new ColumnSet(ReadColumns), TopCount = most };
        query.Criteria.AddCondition(JobTypeColumn, ConditionOperator.Equal, (int)ProcessingJobType.RulesEvaluation);
        query.Criteria.AddCondition(CreatedByColumn, ConditionOperator.Equal, app);
        query.Criteria.AddCondition(CreatedOnBehalfByColumn, ConditionOperator.Null);
        return query;
    }

    private Dictionary<string, object> CloseChoiceFields(StoredCloseChoice read, RunCloseChoice next)
    {
        // A copy: what the caller read stays what was stored, whether or not the write is applied.
        var state = RulesRunState.TryParse(read.State.Serialize())!;
        state.CloseChoice = next;
        state.Status = RulesRunStatus.Completed;
        state.ErrorCode = next.Listed ? CloseChoiceListedCode : next is { Started: false, Ended: null } ? CloseChoiceWaitingCode : null;
        return FinishFields(state);
    }

    private static CloseChoiceAnswer CloseChoiceOf(Guid runId, Entity row, Guid app)
    {
        var stored = StoredOf(row, IntegrityOf(row, app));
        if (!stored.IsIntact || row.Id != runId || row.GetAttributeValue<OptionSetValue>(JobTypeColumn)?.Value != (int)ProcessingJobType.RulesEvaluation)
            return new CloseChoiceAnswer(TaskChoiceReadOutcome.NotTrusted);
        if (stored.State is not { } state || string.IsNullOrWhiteSpace(stored.RowVersion))
            return new CloseChoiceAnswer(TaskChoiceReadOutcome.Unavailable);
        return !stored.IsMarkedTampered && IsCloseChoice(runId, state)
            ? new CloseChoiceAnswer(TaskChoiceReadOutcome.Choice, new StoredCloseChoice(state, stored.RowVersion))
            : new CloseChoiceAnswer(TaskChoiceReadOutcome.NotTrusted);
    }

    /// <summary>Whether <paramref name="state"/> is a close record as this recorder writes it.</summary>
    private static bool IsCloseChoice(Guid runId, RulesRunState state) =>
        state is { Status: RulesRunStatus.InProgress or RulesRunStatus.Completed, CloseChoice: { Tasks.Count: > 0 } choice } && !string.IsNullOrWhiteSpace(state.ActionTypeCode)
        && state.RightId != Guid.Empty && choice.CloseId != Guid.Empty && choice.TaskId != Guid.Empty && choice.SourceActionId != Guid.Empty && choice.ClosedBy != Guid.Empty
        && choice.PlannedActionId != Guid.Empty && choice.Tries >= 0
        && runId == CloseChoiceRunIdFor(choice.CloseId) && IsIdentityOf(state, runId, Guid.Empty, state.RightId, CloseChoicePassKey(choice.CloseId))
        && Enum.TryParse<ContentCompletionOutcome>(choice.Outcome, ignoreCase: false, out var outcome) && Enum.IsDefined(outcome) && outcome.ToString() == choice.Outcome
        && LocalDatePattern.Iso.Parse(choice.ClosedOn ?? string.Empty).Success && InstantPattern.ExtendedIso.Parse(choice.ChosenAt ?? string.Empty).Success
        && choice.Tasks.All(task => task is { NotCounted: false, NewerDueDate: null } && task.RightId == state.RightId && IsLeftOutTaskOf(task, choice.PlannedActionId))
        && choice.Tasks.DistinctBy(task => (task.RuleKey, task.MemberKey)).Count() == choice.Tasks.Count;
}
