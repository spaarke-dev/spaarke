using System.Data;
using System.Globalization;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using NodaTime;
using NodaTime.Text;
using Spaarke.Dataverse;
using Spaarke.Rules.Evaluation;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Notifications;

namespace Sprk.Bff.Api.Services.Rules.Evaluation;

/// <summary>One Task a person left out when recording an Action, as the choice row keeps it (task 408b-2).</summary>
public sealed record RunLeftOutTask
{
    /// <summary>The rule key of the Task.</summary>
    public string RuleKey { get; init; } = string.Empty;

    /// <summary>The rule version that planned the Task when the person decided.</summary>
    public int RuleVersion { get; init; }

    /// <summary>The block the Task would belong to.</summary>
    public string BlockId { get; init; } = string.Empty;

    /// <summary>The member key, exactly as the plan spells it.</summary>
    public string MemberKey { get; init; } = string.Empty;

    /// <summary>The right the Task would be on.</summary>
    public Guid RightId { get; init; }

    /// <summary>The due date the person saw, <c>yyyy-MM-dd</c>.</summary>
    public string SeenDueDate { get; init; } = string.Empty;

    /// <summary>Whether the person gave a reason. The text of it is not in this document.</summary>
    public bool HasReason { get; init; }

    /// <summary>The due date a later run gave the Task, <c>yyyy-MM-dd</c>; null while the date the person saw is the last one.</summary>
    public string? NewerDueDate { get; init; }

    /// <summary>The run that gave <see cref="NewerDueDate"/>; set with it.</summary>
    public Guid? NewerDueDateRunId { get; init; }

    /// <summary>True when the entry does not count: the Task was created (<see cref="TaskChoiceEntry.NotCounted"/>).</summary>
    public bool NotCounted { get; init; }

    /// <summary>The last date of the Task: the one a later run gave, or the one the person saw.</summary>
    internal LocalDate DueDate => LocalDatePattern.Iso.Parse(NewerDueDate ?? SeenDueDate).GetValueOrThrow();

    /// <summary>The Task by its keys.</summary>
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{RuleKey} v{RuleVersion} {MemberKey} ({RightId:D})");
}

/// <summary>What a person decided when recording an Action (task 408b-2): who, when, and the Tasks left out.</summary>
public sealed record RunTaskChoice
{
    /// <summary>The person (<c>systemuser</c>).</summary>
    public Guid ChosenBy { get; init; }

    /// <summary>When the person chose, ISO 8601 UTC.</summary>
    public string ChosenAt { get; init; } = string.Empty;

    /// <summary>The Tasks left out. Never empty.</summary>
    public IReadOnlyList<RunLeftOutTask> Tasks { get; init; } = [];
}

/// <summary>A trusted choice row.</summary>
/// <param name="ActionId">The Action it is about.</param>
/// <param name="RightId">That Action's own right.</param>
/// <param name="ActionTypeCode">The type of the Action.</param>
/// <param name="Choice">What the person decided.</param>
internal sealed record StoredTaskChoice(Guid ActionId, Guid RightId, string ActionTypeCode, RunTaskChoice Choice)
{
    /// <summary>When the person chose.</summary>
    internal Instant ChosenAt => InstantPattern.ExtendedIso.Parse(Choice.ChosenAt).GetValueOrThrow();

    /// <summary>The choice as <see cref="TaskChoices.Apply"/> takes it. The entries have no reason text: the document has none.</summary>
    internal TaskChoice ToChoice() => new(ActionId.ToString("D", CultureInfo.InvariantCulture), Choice.Tasks.Select(task => new TaskChoiceEntry
    {
        RuleKey = task.RuleKey,
        RuleVersion = task.RuleVersion,
        BlockId = task.BlockId,
        MemberKey = task.MemberKey,
        RightId = task.RightId.ToString("D", CultureInfo.InvariantCulture),
        SeenDueDate = LocalDatePattern.Iso.Parse(task.SeenDueDate).GetValueOrThrow(),
        NotCounted = task.NotCounted,
    }).ToList());

    /// <summary>The Task <paramref name="entry"/> (one of <see cref="ToChoice"/>) names, as it is stored.</summary>
    internal RunLeftOutTask TaskOf(TaskChoiceEntry entry) =>
        Choice.Tasks.First(task => string.Equals(task.RuleKey, entry.RuleKey, StringComparison.Ordinal) && string.Equals(task.MemberKey, entry.MemberKey, StringComparison.Ordinal)
                                   && string.Equals(task.RightId.ToString("D", CultureInfo.InvariantCulture), entry.RightId, StringComparison.Ordinal));

    /// <summary>The one Task with these keys that counts as left out; null when there is none, or more than one.</summary>
    /// <param name="rightId">The right the Task would be on.</param>
    /// <param name="ruleKey">The rule key of the Task.</param>
    /// <param name="memberKey">The member key of the Task.</param>
    internal RunLeftOutTask? CountedTaskOf(Guid rightId, string ruleKey, string memberKey) =>
        Choice.Tasks.Where(task => !task.NotCounted && RunRecorder.IsTask(task, rightId, ruleKey, memberKey)).ToList() is [var only] ? only : null;
}

/// <summary>A date that a later run gives a left-out Task (<see cref="RunRecorder.RefreshTaskChoiceAsync"/>).</summary>
/// <param name="RightId">The right the Task would be on.</param>
/// <param name="RuleKey">The rule key of the Task.</param>
/// <param name="MemberKey">The member key of the Task.</param>
/// <param name="Before">The date the run found stored. When another one is stored now, nothing is written for the Task.</param>
/// <param name="After">The date the run gives.</param>
internal readonly record struct TaskChoiceDate(Guid RightId, string RuleKey, string MemberKey, LocalDate Before, LocalDate After);

/// <summary>A left-out Task whose date is put back to the one before a run (<see cref="RunRecorder.RestoreTaskChoiceDatesAsync"/>).</summary>
/// <param name="RightId">The right the Task would be on.</param>
/// <param name="RuleKey">The rule key of the Task.</param>
/// <param name="MemberKey">The member key of the Task.</param>
/// <param name="Before">The date before the run.</param>
/// <param name="BeforeIsSeenDate">True when that is the date the person saw: no run had given another one.</param>
/// <param name="BeforeRunId">The run that had given it, which tells that the date is as before already. Null with <paramref name="BeforeIsSeenDate"/> false: not known, and the
/// date stays.</param>
internal readonly record struct TaskChoiceRestore(Guid RightId, string RuleKey, string MemberKey, LocalDate Before, bool BeforeIsSeenDate, Guid? BeforeRunId);

/// <summary>How the date of one left-out Task stands to the run that is undone.</summary>
internal enum TaskChoiceDateState
{
    /// <summary>The choice has no such Task.</summary>
    NoTask = 0,

    /// <summary>The run gave the date: it is put back.</summary>
    OfTheRun,

    /// <summary>It is the date before the run already: nothing had changed it, or this same rollback put it back.</summary>
    AsBefore,

    /// <summary>Another run gave the date. It stays.</summary>
    OfAnotherRun,

    /// <summary>The run gave the date, and what was there before it is not known. It stays.</summary>
    BeforeNotKnown,
}

/// <summary>The answer of <see cref="RunRecorder.RestoreTaskChoiceDatesAsync"/>.</summary>
/// <param name="Outcome">What was written; it says something only about the Tasks that are <see cref="TaskChoiceDateState.OfTheRun"/>.</param>
/// <param name="States">The state of each Task asked for, in that order. Empty when there is no trusted choice, or it could not be read.</param>
internal sealed record TaskChoiceRestoreAnswer(TaskChoiceRefreshOutcome Outcome, IReadOnlyList<TaskChoiceDateState> States);

/// <summary>
/// What <see cref="RunRecorder.RefreshTaskChoiceAsync"/>, <see cref="RunRecorder.RestoreTaskChoiceDatesAsync"/> or <see cref="RunRecorder.MarkTaskChoiceNotCountedAsync"/> did.
/// <see cref="Unavailable"/> is the default on purpose.
/// </summary>
internal enum TaskChoiceRefreshOutcome
{
    /// <summary>It is not known whether the change is stored. The same call may be made again.</summary>
    Unavailable = 0,

    /// <summary>Stored now.</summary>
    Written,

    /// <summary>The choice has these dates or marks already, or none of them is for it any more. Nothing was written. Also when it was only asked what would be.</summary>
    NothingToWrite,

    /// <summary>There is no choice, or none that is trusted. Nothing was written.</summary>
    NoChoice,

    /// <summary>Somebody else wrote the row in between. Nothing was written.</summary>
    Conflict,
}

/// <summary>What <see cref="RunRecorder.DropTaskChoiceAsync"/> found and did. <see cref="Unavailable"/> is the default on purpose.</summary>
internal enum TaskChoiceDropOutcome
{
    /// <summary>It is not known, or not stored. The Action is not evaluated yet; the same call may be made again.</summary>
    Unavailable = 0,

    /// <summary>The Action has no choice that counts, so its evaluation creates every Task.</summary>
    Dropped,

    /// <summary>The Action has a choice and its first run, which has read the choice or may have: its Tasks are as they are.</summary>
    HasRun,
}

/// <summary>What a read of an Action's choice says. <see cref="Unavailable"/> is the default on purpose: an answer nobody gave is never "none".</summary>
internal enum TaskChoiceReadOutcome
{
    /// <summary>The row could not be read, or its text is no run document. Never taken for "none".</summary>
    Unavailable = 0,

    /// <summary>Dataverse's own answer that there is no row: nothing was left out.</summary>
    None,

    /// <summary>The choice, written by this application and unchanged since.</summary>
    Choice,

    /// <summary>A row is there that this application did not write, that somebody else changed, or that is not the choice of this Action. Never taken for "none".</summary>
    NotTrusted,
}

/// <summary>The answer about one Action's choice.</summary>
/// <param name="Outcome">What was found.</param>
/// <param name="Found">The choice; set only for <see cref="TaskChoiceReadOutcome.Choice"/>.</param>
internal readonly record struct TaskChoiceAnswer(TaskChoiceReadOutcome Outcome, StoredTaskChoice? Found = null);

/// <summary>What <see cref="RunRecorder.RecordTaskChoiceAsync"/> did. <see cref="Unavailable"/> is the default on purpose.</summary>
internal enum TaskChoiceWriteOutcome
{
    /// <summary>It is not known whether the choice is stored. The same call may be made again.</summary>
    Unavailable = 0,

    /// <summary>Stored now.</summary>
    Stored,

    /// <summary>The Action has this same choice already. Nothing was written.</summary>
    AlreadyStored,

    /// <summary>The Action has a choice with other content, which stands. Nothing was written.</summary>
    ExistsWithOtherContent,

    /// <summary>A row is there that is not a trusted choice of this Action. Nothing was written.</summary>
    NotTrusted,

    /// <summary>No team was decided as the owner. Nothing was written.</summary>
    OwnerUndecided,

    /// <summary>More Tasks than a row holds. Nothing was written.</summary>
    TooLarge,
}

/// <summary>The trusted choices of the Actions of some rights (<see cref="RunRecorder.FindTaskChoicesAsync"/>).</summary>
/// <param name="Choices">The trusted ones, by Action id.</param>
/// <param name="NotTrusted">How many rows were there that are not trusted.</param>
internal sealed record TaskChoicesOfRights(IReadOnlyList<StoredTaskChoice> Choices, int NotTrusted);

/// <summary>
/// The Tasks a person left out when recording an Action (spaarke-rules-engine-r1 task 408b-2): one row of the rules run kind per Action and right.
/// </summary>
/// <remarks>
/// <para><b>Key.</b> The run id of (Action, the Action's own right, <see cref="TaskChoicePassKey"/>). The pass key is reserved
/// (<see cref="EvaluateActionJobHandler.IsReservedPassKey"/>), so no evaluation ever has this id. The row is Completed when it is created; nothing is run for it.</para>
/// <para><b>Written once.</b> What the person decided stands: no method changes who, when, which Tasks, the date the person saw or whether there was a reason.
/// <see cref="MarkTaskChoiceNotCountedAsync"/> marks an entry whose Task was created; nothing takes the mark away. <see cref="RefreshTaskChoiceAsync"/> stores the date an applied recalculation gives, beside the seen one and with its run, and <see cref="RestoreTaskChoiceDatesAsync"/>
/// puts back what was there before that run. The entries have room for what a later run finds out, and the size is checked with that room taken, so such a write always fits.</para>
/// <para><b>Owner.</b> Handed in by the caller: the owner the Action itself will get, because the row can be written before the Action is. Anything but a team is refused.</para>
/// <para><b>Trust.</b> As for every run row (<see cref="IntegrityOf"/>): created and last modified by this application, on behalf of nobody, and the document names this very
/// Action, right and key. Nothing else is asked: no column that a person writes ever stands in for it.</para>
/// <para><b>Reason.</b> The document says only whether the person gave one. The text is in a field-secured column of its own (<see cref="TaskChoiceReasons"/>), written in the one
/// create of the row and in no other write. Where that column is missing or not field-secured, a choice with a reason is not stored at all.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: the confirmation and candidate rows of this recorder, the same table with the same integrity.
/// (2) Extension: this is one more row kind and one more optional member of <see cref="RulesRunState"/>; the Action's evaluation run cannot hold the choice, because that run
/// starts after it, and a recalculation has other runs. The types of this file are its document and its answers. (3) Cost of doing nothing: what a person left out is not known
/// to any later run, so the Tasks are created.</para>
/// </remarks>
public partial class RunRecorder
{
    /// <summary>The pass key of a choice row: reserved, never an evaluation's.</summary>
    internal const string TaskChoicePassKey = "task-choice";

    /// <summary>The name prefix of a choice row; the id of the Action's right and the id of the Action follow, so the rows of a right are found by the start of the name.</summary>
    internal const string TaskChoiceNamePrefix = "Rules task choice ";

    /// <summary>The most choice rows that are read for one evaluation.</summary>
    internal const int MaxTaskChoices = 5_000;

    /// <summary>Rows of a page of <see cref="FindTaskChoicesAsync"/>.</summary>
    internal const int TaskChoicePageSize = 250;

    /// <summary>
    /// Stores what a person left out when recording an Action, before the Action's first run. The first choice stands: asked again with the same content nothing is written, and
    /// other content is never stored over it. Another text of a reason is not other content: the first text stands, and it is not read here.
    /// </summary>
    /// <param name="actionId">The Action.</param>
    /// <param name="rightId">The Action's own right.</param>
    /// <param name="actionTypeCode">The type of the Action.</param>
    /// <param name="chosenBy">The person (<c>systemuser</c>).</param>
    /// <param name="entries">The Tasks left out (<see cref="TaskChoices.Check"/>), at least one, none marked as not counted.</param>
    /// <param name="owner">The owner the Action itself gets.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <param name="chosenAt">When the person chose; null: now.</param>
    /// <exception cref="ArgumentException">An id is empty, or an entry is not one a plan of this Action can give.</exception>
    internal virtual async Task<TaskChoiceWriteOutcome> RecordTaskChoiceAsync(
        Guid actionId, Guid rightId, string actionTypeCode, Guid chosenBy, IReadOnlyList<TaskChoiceEntry> entries, RecordOwnerResolution owner, CancellationToken ct,
        Instant? chosenAt = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actionTypeCode);
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(owner);
        if (actionId == Guid.Empty || rightId == Guid.Empty || chosenBy == Guid.Empty)
            throw new ArgumentException("A choice names its Action, its right and its person.");

        var state = NewTaskChoice(actionId, rightId, actionTypeCode, chosenBy, entries, chosenAt ?? Instant.FromDateTimeOffset(_time.GetUtcNow()));
        var runId = state.RunId;
        if (TrustedTaskChoiceOf(runId, state) is not { } choice || choice.Choice.Tasks.Any(task => task.NotCounted)
            || entries.Any(entry => entry.Reason is not null && string.IsNullOrWhiteSpace(entry.Reason)))
            throw new ArgumentException("An entry is not one a plan of this Action can give, or a Task is named twice.", nameof(entries));

        if (!owner.IsOwned)
        {
            _logger.LogWarning("[RULES-CHOICE] run {RunId}: no owner team is decided ({ReasonCode}); the choice was not stored.", runId, owner.RefusalCode ?? owner.Outcome.ToString());
            return TaskChoiceWriteOutcome.OwnerUndecided;
        }

        if (!FitsWithLaterFields(state) || !TaskChoiceReasons.Fit(entries))
        {
            _logger.LogWarning("[RULES-CHOICE] run {RunId}: {Count} left-out Task(s) do not fit one row; the choice was not stored.", runId, entries.Count);
            return TaskChoiceWriteOutcome.TooLarge;
        }

        try
        {
            if (entries.Any(entry => entry.Reason is not null) && !await CanKeepReasonsAsync(ct).ConfigureAwait(false))
            {
                _logger.LogError("[RULES-CHOICE] run {RunId}: {Table}.{Column} is missing or not field-secured; the choice was not stored.", runId, RunEntity, TaskChoiceReasons.Column);
                return TaskChoiceWriteOutcome.Unavailable;
            }

            await CreateTaskChoiceRowAsync(state, entries, owner, ct).ConfigureAwait(false);
            return TaskChoiceWriteOutcome.Stored;
        }
        catch (Exception ex) when (OutboxService.IsDuplicateRow(ex))
        {
            var there = await ReadTaskChoiceAsync(actionId, rightId, ct).ConfigureAwait(false);
            return there.Outcome switch
            {
                TaskChoiceReadOutcome.Choice when !IsSameChoice(there.Found!, choice) => TaskChoiceWriteOutcome.ExistsWithOtherContent,
                TaskChoiceReadOutcome.Choice => await WasDroppedAsync(there.Found!, ct).ConfigureAwait(false) switch
                {
                    null => TaskChoiceWriteOutcome.Unavailable,
                    true => TaskChoiceWriteOutcome.ExistsWithOtherContent,
                    false => TaskChoiceWriteOutcome.AlreadyStored,
                },
                TaskChoiceReadOutcome.NotTrusted => TaskChoiceWriteOutcome.NotTrusted,
                _ => TaskChoiceWriteOutcome.Unavailable,
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-CHOICE] run {RunId}: the choice could not be stored ({ExceptionType}).", runId, ex.GetType().Name);
            return TaskChoiceWriteOutcome.Unavailable;
        }
    }

    /// <summary>
    /// <see cref="RecordTaskChoiceAsync"/> for an Action that is recorded: the owner is decided now from that Action, by the rule of its other run rows
    /// (<see cref="StartAsync"/>). A decision that faults is <see cref="TaskChoiceWriteOutcome.Unavailable"/>, and then nothing was written.
    /// </summary>
    internal virtual async Task<TaskChoiceWriteOutcome> RecordTaskChoiceOfActionAsync(
        Guid actionId, Guid rightId, string actionTypeCode, Guid chosenBy, IReadOnlyList<TaskChoiceEntry> entries, CancellationToken ct, Instant? chosenAt = null)
    {
        RecordOwnerResolution owner;
        try
        {
            owner = await _owners.ResolveOwnerAsync(RecordOwnershipContext.ContentOf(ActionEntity, actionId), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-CHOICE] Action {ActionEventId}: the owner of its choice could not be decided ({ExceptionType}); the choice was not stored.", actionId, ex.GetType().Name);
            return TaskChoiceWriteOutcome.Unavailable;
        }

        return await RecordTaskChoiceAsync(actionId, rightId, actionTypeCode, chosenBy, entries, owner, ct, chosenAt).ConfigureAwait(false);
    }

    /// <summary>
    /// Whether the Action has this very choice, with the text of each reason that <paramref name="asked"/> still has: the row as it is now, this application's own and unchanged. Writes
    /// nothing. <see cref="TaskChoiceWriteOutcome.AlreadyStored"/>: it has. <see cref="TaskChoiceWriteOutcome.ExistsWithOtherContent"/>: it has another choice, or another text, which
    /// stands. <see cref="TaskChoiceWriteOutcome.NotTrusted"/>: the row is not trusted, or there is none and a text is missing, so none can be made of what is asked.
    /// <see cref="TaskChoiceWriteOutcome.Unavailable"/>: it could not be read, a text of it could not, or it is not there while the texts still are. No text is given back or logged. Never
    /// throws but for the caller's own cancellation.
    /// </summary>
    /// <param name="actionId">The Action.</param>
    /// <param name="rightId">The Action's own right.</param>
    /// <param name="actionTypeCode">The type of the Action.</param>
    /// <param name="chosenBy">The person (<c>systemuser</c>).</param>
    /// <param name="asked">The Tasks left out, each with whether the person gave a reason. Only an entry that still has the text is compared by it.</param>
    /// <param name="ct">The cancellation token.</param>
    internal virtual async Task<TaskChoiceWriteOutcome> CheckStoredTaskChoiceAsync(
        Guid actionId, Guid rightId, string actionTypeCode, Guid chosenBy, IReadOnlyList<(TaskChoiceEntry Task, bool HasReason)> asked, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(asked);
        var tasks = asked.Select(task => (Task: LeftOutTaskOf(task.Task) with { HasReason = task.HasReason }, Text: task.Task.Reason)).ToList();
        var choice = new StoredTaskChoice(actionId, rightId, actionTypeCode, new RunTaskChoice { ChosenBy = chosenBy, Tasks = [.. tasks.Select(task => task.Task)] });
        var runId = RunIdFor(actionId, rightId, TaskChoicePassKey);
        try
        {
            var app = await _entities.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
            if (app == Guid.Empty)
                throw new InvalidOperationException("The application's own identity is not known.");

            Entity row;
            try
            {
                row = await _entities.RetrieveAsync(RunEntity, runId, [.. ReadColumns, TaskChoiceReasons.Column], ct).ConfigureAwait(false)
                      ?? throw new InvalidOperationException("The read answered no row.");
            }
            catch (Exception ex) when (RecordContainerResolver.IsRecordNotFoundInChain(ex))
            {
                _logger.LogWarning("[RULES-CHOICE] run {RunId}: the choice is not there.", runId);
                return tasks.Exists(task => task.Task.HasReason && task.Text is null) ? TaskChoiceWriteOutcome.NotTrusted : TaskChoiceWriteOutcome.Unavailable;
            }

            var answer = TaskChoiceOf(runId, row, app);
            if (answer.Found is not { } found)
                return answer.Outcome == TaskChoiceReadOutcome.NotTrusted ? TaskChoiceWriteOutcome.NotTrusted : TaskChoiceWriteOutcome.Unavailable;
            if (!IsSameChoice(found, choice))
                return TaskChoiceWriteOutcome.ExistsWithOtherContent;

            var texts = row.GetAttributeValue<string>(TaskChoiceReasons.Column);
            var pairs = tasks.Where(task => task.Text is not null).Select(task => (task.Text, Stored: TaskChoiceReasons.ReasonOf(texts, task.Task))).ToList();
            if (pairs.Exists(pair => pair.Stored is null))
            {
                _logger.LogWarning("[RULES-CHOICE] run {RunId}: a reason that was given cannot be read back.", runId);
                return TaskChoiceWriteOutcome.Unavailable;
            }

            return pairs.TrueForAll(pair => string.Equals(pair.Text, pair.Stored, StringComparison.Ordinal))
                ? TaskChoiceWriteOutcome.AlreadyStored
                : TaskChoiceWriteOutcome.ExistsWithOtherContent;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-CHOICE] run {RunId}: the choice could not be read back ({ExceptionType}).", runId, ex.GetType().Name);
            return TaskChoiceWriteOutcome.Unavailable;
        }
    }

    /// <summary>
    /// Whether this environment can keep reasons: <see cref="TaskChoiceReasons.Column"/> is there and its metadata says that it is field-secured. A read that faults is thrown.
    /// </summary>
    internal virtual async Task<bool> CanKeepReasonsAsync(CancellationToken ct) =>
        (await _entities.GetColumnMetadataAsync(RunEntity, ct).ConfigureAwait(false)).TryGetValue(TaskChoiceReasons.Column, out var column) && column.IsSecured == true;

    /// <summary>
    /// The reason of <paramref name="task"/> of <paramref name="choice"/>; null when it cannot be told now: the row is not the trusted choice any more, or its text is not there, not
    /// readable or not about that Task. Only <see cref="LeftOutTaskVisibility"/> calls this, after it has asked for the person. Never throws but for the caller's own cancellation.
    /// </summary>
    internal virtual async Task<string?> ReadReasonAsync(StoredTaskChoice choice, RunLeftOutTask task, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(choice);
        ArgumentNullException.ThrowIfNull(task);
        var runId = RunIdFor(choice.ActionId, choice.RightId, TaskChoicePassKey);
        try
        {
            var app = await _entities.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
            var row = await _entities.RetrieveAsync(RunEntity, runId, [.. ReadColumns, TaskChoiceReasons.Column], ct).ConfigureAwait(false);
            var reason = row is not null && app != Guid.Empty && TaskChoiceOf(runId, row, app).Outcome == TaskChoiceReadOutcome.Choice
                ? TaskChoiceReasons.ReasonOf(row.GetAttributeValue<string>(TaskChoiceReasons.Column), task)
                : null;
            if (reason is null)
                _logger.LogWarning("[RULES-CHOICE] run {RunId}: a reason that was given cannot be read back.", runId);
            return reason;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-CHOICE] run {RunId}: a reason that was given could not be read ({ExceptionType}).", runId, ex.GetType().Name);
            return null;
        }
    }

    /// <summary>Whether one row holds the choice and its reasons, also when a later run has filled every field of it. Asked before the person's decision is stored.</summary>
    internal static bool TaskChoiceFits(Guid actionId, Guid rightId, string actionTypeCode, Guid chosenBy, IReadOnlyList<TaskChoiceEntry> entries) =>
        TaskChoiceReasons.Fit(entries) && FitsWithLaterFields(NewTaskChoice(actionId, rightId, actionTypeCode, chosenBy, entries, Instant.MaxValue));

    private static RulesRunState NewTaskChoice(Guid actionId, Guid rightId, string actionTypeCode, Guid chosenBy, IReadOnlyList<TaskChoiceEntry> entries, Instant at) => new()
    {
        RunId = RunIdFor(actionId, rightId, TaskChoicePassKey),
        ActionEventId = actionId,
        RightId = rightId,
        PassKey = TaskChoicePassKey,
        ActionTypeCode = actionTypeCode,
        Status = RulesRunStatus.Completed,
        TaskChoice = new RunTaskChoice
        {
            ChosenBy = chosenBy,
            ChosenAt = RulesRunState.FormatInstant(at),
            Tasks = entries.Select(LeftOutTaskOf).ToList(),
        },
    };

    /// <summary>
    /// What a person left out when recording <paramref name="actionId"/>. "None" is only Dataverse's own answer that there is no row; a row that is not trusted and a read that
    /// failed have answers of their own. Never throws but for the caller's own cancellation.
    /// </summary>
    internal virtual async Task<TaskChoiceAnswer> ReadTaskChoiceAsync(Guid actionId, Guid rightId, CancellationToken ct)
    {
        var (answer, _) = await ReadTaskChoiceRowAsync(actionId, rightId, ct).ConfigureAwait(false);
        return answer;
    }

    /// <summary>
    /// Stores the dates an applied recalculation gives the left-out Tasks of <paramref name="actionId"/>, each beside the date the person saw and with the run that gave it.
    /// Everything else of the choice stays as it is. Written only over the row that was read, as this application; the same dates again write nothing. Never throws but for the
    /// caller's own cancellation: the recalculation is applied already, and the next one calculates the date again.
    /// </summary>
    /// <param name="actionId">The Action.</param>
    /// <param name="rightId">The Action's own right.</param>
    /// <param name="runId">The recalculation that was applied.</param>
    /// <param name="dates">The dates, one per Task.</param>
    /// <param name="ct">The cancellation token.</param>
    internal virtual async Task<TaskChoiceRefreshOutcome> RefreshTaskChoiceAsync(
        Guid actionId, Guid rightId, Guid runId, IReadOnlyList<TaskChoiceDate> dates, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dates);
        if (runId == Guid.Empty)
            throw new ArgumentException("A newer date names its run.", nameof(runId));

        var (answer, row) = await ReadTaskChoiceRowAsync(actionId, rightId, ct).ConfigureAwait(false);
        if (answer.Outcome == TaskChoiceReadOutcome.Unavailable)
            return TaskChoiceRefreshOutcome.Unavailable;
        if (answer.Found is not { } found || row?.State is not { } state)
            return TaskChoiceRefreshOutcome.NoChoice;

        var tasks = found.Choice.Tasks.Select(task => dates.Where(date => date.Before == task.DueDate && date.After != task.DueDate && !task.NotCounted
                    && IsTask(task, date.RightId, date.RuleKey, date.MemberKey))
                .Select(date => task with { NewerDueDate = RulesRunState.FormatDate(date.After), NewerDueDateRunId = runId })
                .FirstOrDefault(task))
            .ToList();
        if (tasks.SequenceEqual(found.Choice.Tasks))
            return TaskChoiceRefreshOutcome.NothingToWrite;

        return await WriteTaskChoiceAsync(row, state, found.Choice with { Tasks = tasks }, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Marks left-out Tasks of <paramref name="actionId"/> as not counted: the Task was created (<see cref="TaskChoiceEntry.NotCounted"/>). Everything else of the choice stays as
    /// it is, and a mark is never taken away. Written as <see cref="RefreshTaskChoiceAsync"/> writes: only over the row that was read; asked again nothing is written, and a Task
    /// the choice does not have is passed over. Never throws but for the caller's own cancellation.
    /// </summary>
    /// <param name="actionId">The Action.</param>
    /// <param name="rightId">The Action's own right.</param>
    /// <param name="tasks">The Tasks: the right each is on, its rule key and its member key.</param>
    /// <param name="ct">The cancellation token.</param>
    internal virtual async Task<TaskChoiceRefreshOutcome> MarkTaskChoiceNotCountedAsync(
        Guid actionId, Guid rightId, IReadOnlyList<(Guid RightId, string RuleKey, string MemberKey)> tasks, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        var (answer, row) = await ReadTaskChoiceRowAsync(actionId, rightId, ct).ConfigureAwait(false);
        if (answer.Outcome == TaskChoiceReadOutcome.Unavailable)
            return TaskChoiceRefreshOutcome.Unavailable;
        if (answer.Found is not { } found || row?.State is not { } state)
            return TaskChoiceRefreshOutcome.NoChoice;

        var marked = found.Choice.Tasks
            .Select(task => tasks.Any(asked => IsTask(task, asked.RightId, asked.RuleKey, asked.MemberKey)) ? task with { NotCounted = true } : task)
            .ToList();
        return marked.SequenceEqual(found.Choice.Tasks)
            ? TaskChoiceRefreshOutcome.NothingToWrite
            : await WriteTaskChoiceAsync(row, state, found.Choice with { Tasks = marked }, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Before the evaluation of <paramref name="actionId"/> is submitted for a decision whose choice does not count, or that left nothing out: the Action may have a choice already, from an earlier
    /// one. Its Tasks are marked as not counted (<see cref="MarkTaskChoiceNotCountedAsync"/>), so the evaluation creates them. When the Action has its first run already, nothing is marked. A run is
    /// stored before it reads the choice, so the run is looked for again after the mark: with none there, every later run reads the mark. Never throws but for the caller's own cancellation.
    /// </summary>
    /// <param name="actionId">The Action.</param>
    /// <param name="rightId">The Action's own right.</param>
    /// <param name="ct">The cancellation token.</param>
    internal async Task<TaskChoiceDropOutcome> DropTaskChoiceAsync(Guid actionId, Guid rightId, CancellationToken ct)
    {
        try
        {
            var there = await ReadTaskChoiceAsync(actionId, rightId, ct).ConfigureAwait(false);
            if (there.Outcome == TaskChoiceReadOutcome.Unavailable)
                return TaskChoiceDropOutcome.Unavailable;
            if (there.Found is not { } found)
                return TaskChoiceDropOutcome.Dropped;
            if (await HasRunAsync().ConfigureAwait(false))
                return TaskChoiceDropOutcome.HasRun;

            return await MarkTaskChoiceNotCountedAsync(actionId, rightId, [.. found.Choice.Tasks.Select(t => (t.RightId, t.RuleKey, t.MemberKey))], ct).ConfigureAwait(false) switch
            {
                TaskChoiceRefreshOutcome.NoChoice => TaskChoiceDropOutcome.Dropped,
                TaskChoiceRefreshOutcome.Written or TaskChoiceRefreshOutcome.NothingToWrite =>
                    await HasRunAsync().ConfigureAwait(false) ? TaskChoiceDropOutcome.HasRun : TaskChoiceDropOutcome.Dropped,
                _ => TaskChoiceDropOutcome.Unavailable,
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-RUN] the choice of Action {ActionId} could not be looked at ({ExceptionType}).", actionId, ex.GetType().Name);
            return TaskChoiceDropOutcome.Unavailable;
        }

        async Task<bool> HasRunAsync() =>
            await ReadAsync(RunIdFor(actionId, rightId, EvaluateActionJobHandler.DefaultPassKey), ct).ConfigureAwait(false) is not null;
    }

    /// <summary>
    /// Puts the dates that <paramref name="runId"/> gave left-out Tasks of <paramref name="actionId"/> back to what was there before it: the date of an earlier recalculation,
    /// under <paramref name="rollbackRunId"/> as a rollback writes a Task that is there, or none. So a rollback of the earlier recalculation then finds another run here too. Only where the entry still names <paramref name="runId"/>, and only when what was there before is known; every Task asked for gets its answer.
    /// Everything else of the choice stays as it is. Written as <see cref="RefreshTaskChoiceAsync"/> writes; asked again nothing is written. Never throws but for the caller's own
    /// cancellation.
    /// </summary>
    /// <param name="actionId">The Action.</param>
    /// <param name="rightId">The Action's own right.</param>
    /// <param name="runId">The applied recalculation that is undone.</param>
    /// <param name="rollbackRunId">The rollback's own run; to look only, before there is one: <paramref name="runId"/>.</param>
    /// <param name="tasks">The Tasks, each once.</param>
    /// <param name="lookOnly">True to answer without writing.</param>
    /// <param name="ct">The cancellation token.</param>
    internal virtual async Task<TaskChoiceRestoreAnswer> RestoreTaskChoiceDatesAsync(
        Guid actionId, Guid rightId, Guid runId, Guid rollbackRunId, IReadOnlyList<TaskChoiceRestore> tasks, bool lookOnly, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        if (runId == Guid.Empty)
            throw new ArgumentException("The run that is undone is named.", nameof(runId));
        if (rollbackRunId == Guid.Empty || (rollbackRunId == runId && !lookOnly))
            throw new ArgumentException("A rollback has a run of its own.", nameof(rollbackRunId));

        var (answer, row) = await ReadTaskChoiceRowAsync(actionId, rightId, ct).ConfigureAwait(false);
        if (answer.Outcome == TaskChoiceReadOutcome.Unavailable)
            return new TaskChoiceRestoreAnswer(TaskChoiceRefreshOutcome.Unavailable, []);
        if (answer.Found is not { } found || row?.State is not { } state)
            return new TaskChoiceRestoreAnswer(TaskChoiceRefreshOutcome.NoChoice, []);

        var stored = found.Choice.Tasks.ToList();
        var states = new List<TaskChoiceDateState>();
        foreach (var asked in tasks)
        {
            var at = stored.FindIndex(task => IsTask(task, asked.RightId, asked.RuleKey, asked.MemberKey));
            states.Add(at < 0 ? TaskChoiceDateState.NoTask : StateOf(stored[at], asked, runId, rollbackRunId));
            if (states[^1] == TaskChoiceDateState.OfTheRun)
            {
                stored[at] = stored[at] with
                {
                    NewerDueDate = asked.BeforeIsSeenDate ? null : RulesRunState.FormatDate(asked.Before),
                    NewerDueDateRunId = asked.BeforeIsSeenDate ? null : rollbackRunId,
                };
            }
        }

        return new TaskChoiceRestoreAnswer(
            lookOnly || !states.Contains(TaskChoiceDateState.OfTheRun)
                ? TaskChoiceRefreshOutcome.NothingToWrite
                : await WriteTaskChoiceAsync(row, state, found.Choice with { Tasks = stored }, ct).ConfigureAwait(false),
            states);

        static TaskChoiceDateState StateOf(RunLeftOutTask task, TaskChoiceRestore asked, Guid runId, Guid rollbackRunId)
        {
            var known = asked.BeforeIsSeenDate || asked.BeforeRunId is not null;
            if (task.NewerDueDateRunId == runId)
                return known ? TaskChoiceDateState.OfTheRun : TaskChoiceDateState.BeforeNotKnown;
            var asBefore = !known || task.NewerDueDateRunId == asked.BeforeRunId || (!asked.BeforeIsSeenDate && task.NewerDueDateRunId == rollbackRunId);
            return task.DueDate == asked.Before && asBefore ? TaskChoiceDateState.AsBefore : TaskChoiceDateState.OfAnotherRun;
        }
    }

    internal static bool IsTask(RunLeftOutTask task, Guid rightId, string ruleKey, string memberKey) =>
        task.RightId == rightId && string.Equals(task.RuleKey, ruleKey, StringComparison.Ordinal) && string.Equals(task.MemberKey, memberKey, StringComparison.Ordinal);

    /// <summary>Stores <paramref name="choice"/> over the very <paramref name="row"/> it was made from.</summary>
    private async Task<TaskChoiceRefreshOutcome> WriteTaskChoiceAsync(StoredRun row, RulesRunState state, RunTaskChoice choice, CancellationToken ct)
    {
        state.TaskChoice = choice;
        try
        {
            if (string.IsNullOrWhiteSpace(row.RowVersion))
                throw new InvalidOperationException("The choice was read without a row version.");
            await _entities.UpdateIfRowVersionMatchesAsync(
                RunEntity, state.RunId, row.RowVersion, new Dictionary<string, object> { [ResultColumn] = state.Serialize() }, ct).ConfigureAwait(false);
            return TaskChoiceRefreshOutcome.Written;
        }
        catch (DBConcurrencyException)
        {
            return TaskChoiceRefreshOutcome.Conflict;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-CHOICE] run {RunId}: the change could not be stored ({ExceptionType}).", state.RunId, ex.GetType().Name);
            return TaskChoiceRefreshOutcome.Unavailable;
        }
    }

    /// <summary>The read of <see cref="ReadTaskChoiceAsync"/>, with the row it answered from; null when there is none or it could not be read.</summary>
    private async Task<(TaskChoiceAnswer Answer, StoredRun? Row)> ReadTaskChoiceRowAsync(Guid actionId, Guid rightId, CancellationToken ct)
    {
        var runId = RunIdFor(actionId, rightId, TaskChoicePassKey);
        try
        {
            var app = await _entities.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
            if (app == Guid.Empty)
                throw new InvalidOperationException("The application's own identity is not known.");

            Entity row;
            try
            {
                row = await _entities.RetrieveAsync(RunEntity, runId, ReadColumns, ct).ConfigureAwait(false)
                      ?? throw new InvalidOperationException("The read answered no row.");
            }
            catch (Exception ex) when (RecordContainerResolver.IsRecordNotFoundInChain(ex))
            {
                return (new TaskChoiceAnswer(TaskChoiceReadOutcome.None), null);
            }

            var answer = TaskChoiceOf(runId, row, app);
            if (answer.Found is { } found && (found.ActionId != actionId || found.RightId != rightId))
                answer = new TaskChoiceAnswer(TaskChoiceReadOutcome.NotTrusted);
            if (answer.Outcome != TaskChoiceReadOutcome.Choice)
                _logger.LogWarning("[RULES-CHOICE] run {RunId}: the stored choice is not used ({Outcome}).", runId, answer.Outcome);
            return (answer, StoredOf(row, IntegrityOf(row, app)));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-CHOICE] run {RunId}: the choice could not be read ({ExceptionType}).", runId, ex.GetType().Name);
            return (new TaskChoiceAnswer(TaskChoiceReadOutcome.Unavailable), null);
        }
    }

    /// <summary>
    /// The trusted choices of the Actions of <paramref name="rightIds"/>; null when there are more than <see cref="MaxTaskChoices"/> rows. A row that is not trusted is
    /// counted and left out. A fault, a page that cannot be followed and a row that cannot be read are thrown: never a partial answer.
    /// </summary>
    internal virtual async Task<TaskChoicesOfRights?> FindTaskChoicesAsync(IReadOnlyCollection<Guid> rightIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(rightIds);
        if (rightIds.Count == 0 || rightIds.Contains(Guid.Empty))
            throw new ArgumentException("One or more non-empty right ids are required.", nameof(rightIds));

        var app = await _entities.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        if (app == Guid.Empty)
            throw new InvalidOperationException("The application's own identity is not known.");

        // Only rows this application created are asked for: others are no choices, and must not count toward the limit.
        var query = new QueryExpression(RunEntity) { ColumnSet = new ColumnSet(ReadColumns), PageInfo = new PagingInfo { PageNumber = 1, Count = TaskChoicePageSize } };
        query.Criteria.AddCondition(JobTypeColumn, ConditionOperator.Equal, (int)ProcessingJobType.RulesEvaluation);
        query.Criteria.AddCondition(CreatedByColumn, ConditionOperator.Equal, app);
        query.Criteria.AddCondition(CreatedOnBehalfByColumn, ConditionOperator.Null);
        var ofAny = query.Criteria.AddFilter(LogicalOperator.Or);
        foreach (var rightId in rightIds)
            ofAny.AddCondition(NameColumn, ConditionOperator.BeginsWith, $"{TaskChoiceNamePrefix}{rightId:N} ");
        query.AddOrder(RunIdColumn, OrderType.Ascending);

        var rows = new List<Entity>();
        while (true)
        {
            var page = await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)
                       ?? throw new InvalidOperationException("The read of the choices answered no result.");
            rows.AddRange(page.Entities);
            if (rows.Count > MaxTaskChoices)
                return null;
            if (!page.MoreRecords)
                break;
            if (page.Entities.Count == 0)
                throw new InvalidOperationException("The read of the choices announced a further page and returned an empty one.");
            query.PageInfo = new PagingInfo { PageNumber = query.PageInfo.PageNumber + 1, Count = TaskChoicePageSize, PagingCookie = page.PagingCookie };
        }

        var choices = new List<StoredTaskChoice>();
        foreach (var row in rows)
        {
            var answer = TaskChoiceOf(row.Id, row, app);
            if (answer.Outcome == TaskChoiceReadOutcome.Unavailable)
                throw new InvalidOperationException($"The choice row {row.Id} is no run document.");
            if (answer.Found is { } found && rightIds.Contains(found.RightId))
                choices.Add(found);
        }

        if (choices.Count < rows.Count)
            _logger.LogWarning("[RULES-CHOICE] {Count} choice row(s) are not used: they are not as this application wrote them.", rows.Count - choices.Count);
        return new TaskChoicesOfRights([.. choices.OrderBy(choice => choice.ActionId)], rows.Count - choices.Count);
    }

    /// <summary>What the choice row <paramref name="row"/> says: never <see cref="TaskChoiceReadOutcome.None"/>.</summary>
    private static TaskChoiceAnswer TaskChoiceOf(Guid runId, Entity row, Guid app)
    {
        var stored = StoredOf(row, IntegrityOf(row, app));
        if (!stored.IsIntact || row.Id != runId || row.GetAttributeValue<OptionSetValue>(JobTypeColumn)?.Value != (int)ProcessingJobType.RulesEvaluation)
            return new TaskChoiceAnswer(TaskChoiceReadOutcome.NotTrusted);
        if (stored.State is not { } state)
            return new TaskChoiceAnswer(TaskChoiceReadOutcome.Unavailable);
        return !stored.IsMarkedTampered && TrustedTaskChoiceOf(runId, state) is { } choice
            ? new TaskChoiceAnswer(TaskChoiceReadOutcome.Choice, choice)
            : new TaskChoiceAnswer(TaskChoiceReadOutcome.NotTrusted);
    }

    /// <summary>The choice in <paramref name="state"/>, or null when it is not one this recorder writes for the Action and right it names.</summary>
    internal static StoredTaskChoice? TrustedTaskChoiceOf(Guid runId, RulesRunState state)
    {
        if (state.ActionEventId == Guid.Empty || state.RightId == Guid.Empty || state.Status != RulesRunStatus.Completed
            || runId != RunIdFor(state.ActionEventId, state.RightId, TaskChoicePassKey)
            || !IsIdentityOf(state, runId, state.ActionEventId, state.RightId, TaskChoicePassKey)
            || string.IsNullOrWhiteSpace(state.ActionTypeCode)
            || state.TaskChoice is not { Tasks.Count: > 0 } choice || choice.ChosenBy == Guid.Empty
            || !InstantPattern.ExtendedIso.Parse(choice.ChosenAt ?? string.Empty).Success
            || !choice.Tasks.All(task => task is not null && IsLeftOutTaskOf(task, state.ActionEventId))
            || choice.Tasks.DistinctBy(task => (task.RuleKey, task.MemberKey, task.RightId)).Count() != choice.Tasks.Count)
        {
            return null;
        }

        return new StoredTaskChoice(state.ActionEventId, state.RightId, state.ActionTypeCode, choice);
    }

    /// <summary>
    /// Whether <paramref name="task"/> is one a plan of <paramref name="actionId"/> can hold: complete, with dates that read as dates and a block id that is the one of this
    /// Action and rule version, or the one its member key starts with when it is a Task added to an earlier block.
    /// </summary>
    private static bool IsLeftOutTaskOf(RunLeftOutTask task, Guid actionId)
    {
        if (string.IsNullOrWhiteSpace(task.RuleKey) || task.RuleVersion < 1 || string.IsNullOrWhiteSpace(task.BlockId) || string.IsNullOrWhiteSpace(task.MemberKey)
            || task.RightId == Guid.Empty || !IsDate(task.SeenDueDate)
            || (task.NewerDueDate is null) != (task.NewerDueDateRunId is null)
            || (task.NewerDueDate is { } newer && (!IsDate(newer) || task.NewerDueDateRunId == Guid.Empty)))
        {
            return false;
        }

        if (task.MemberKey.Length > task.BlockId.Length + 1 && task.MemberKey.StartsWith(task.BlockId + "/", StringComparison.Ordinal))
            return true;
        try
        {
            return string.Equals(task.BlockId, BlockKeys.BlockId(actionId.ToString("D", CultureInfo.InvariantCulture), task.RuleKey, task.RuleVersion), StringComparison.Ordinal);
        }
        catch (ArgumentException)
        {
            return false; // a rule key that is no text
        }

        static bool IsDate(string? text) => text is not null && LocalDatePattern.Iso.Parse(text).Success;
    }

    private static RunLeftOutTask LeftOutTaskOf(TaskChoiceEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return new RunLeftOutTask
        {
            RuleKey = entry.RuleKey,
            RuleVersion = entry.RuleVersion,
            BlockId = entry.BlockId,
            MemberKey = entry.MemberKey,
            RightId = Guid.TryParseExact(entry.RightId, "D", out var right) ? right : Guid.Empty, // refused below as no right
            SeenDueDate = RulesRunState.FormatDate(entry.SeenDueDate),
            HasReason = entry.Reason is not null,
            NotCounted = entry.NotCounted,
        };
    }

    /// <summary>Whether two choices of one Action say the same: the same person, type and Tasks, in any order. When it was stored, and what a later run added, is no part of it.</summary>
    private static bool IsSameChoice(StoredTaskChoice stored, StoredTaskChoice asked) =>
        string.Equals(stored.ActionTypeCode, asked.ActionTypeCode, StringComparison.Ordinal)
        && stored.Choice.ChosenBy == asked.Choice.ChosenBy
        && stored.Choice.Tasks.Select(AsChosen).ToHashSet().SetEquals(asked.Choice.Tasks.Select(AsChosen));

    /// <summary>
    /// Whether <paramref name="found"/> was dropped by a later decision (<see cref="DropTaskChoiceAsync"/>): every Task is marked before the Action has its first run. A mark is not taken away, so the
    /// same Tasks left out again are then not what the Action has. Null when the run cannot be read.
    /// </summary>
    private async Task<bool?> WasDroppedAsync(StoredTaskChoice found, CancellationToken ct)
    {
        if (!found.Choice.Tasks.All(task => task.NotCounted))
            return false;
        try
        {
            return await ReadAsync(RunIdFor(found.ActionId, found.RightId, EvaluateActionJobHandler.DefaultPassKey), ct).ConfigureAwait(false) is null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-CHOICE] the first run of Action {ActionId} could not be read ({ExceptionType}).", found.ActionId, ex.GetType().Name);
            return null;
        }
    }

    private static RunLeftOutTask AsChosen(RunLeftOutTask task) => task with { NewerDueDate = null, NewerDueDateRunId = null, NotCounted = false };

    /// <summary>Whether the row holds <paramref name="state"/> also when a later run has filled every field that is empty now.</summary>
    private static bool FitsWithLaterFields(RulesRunState state)
    {
        // The mark stays false here: that is the longer of its two texts.
        var filled = RulesRunState.TryParse(state.Serialize())!;
        filled.TaskChoice = state.TaskChoice! with
        {
            Tasks = state.TaskChoice.Tasks.Select(task => task with { NewerDueDate = task.SeenDueDate, NewerDueDateRunId = state.RunId }).ToList(),
        };
        return filled.Serialize().Length <= RulesRunState.MaxLength;
    }

    /// <summary>The one create of a choice row, complete at once. Never one without a team: the owner is the caller's answer, and there is no fallback here.</summary>
    private async Task CreateTaskChoiceRowAsync(RulesRunState state, IReadOnlyList<TaskChoiceEntry> entries, RecordOwnerResolution owner, CancellationToken ct)
    {
        var runId = state.RunId;
        if (owner is not { IsOwned: true, OwningTeamId: { } team })
            throw new InvalidOperationException($"Run {runId}: no owner team is decided; refusing to create a choice row that the application would own.");

        var row = new Entity(RunEntity, runId)
        {
            [JobTypeColumn] = new OptionSetValue((int)ProcessingJobType.RulesEvaluation),
            ["ownerid"] = new EntityReference("team", team),
        };
        // The person is in the document.
        FillNewRow(row, state, $"{TaskChoiceNamePrefix}{state.RightId:N} {state.ActionEventId:N}", state.ActionEventId.ToString("N"));
        state.Status = RulesRunStatus.Completed;
        foreach (var (column, value) in FinishFields(state).Where(field => field.Value is not DBNull))
            row[column] = value;
        if (TaskChoiceReasons.TextOf(entries) is { } reasons)
            row[TaskChoiceReasons.Column] = reasons;
        await _entities.CreateAsync(row, ct).ConfigureAwait(false);
    }
}
