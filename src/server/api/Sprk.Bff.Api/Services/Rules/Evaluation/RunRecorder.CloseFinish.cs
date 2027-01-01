using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using NodaTime;
using NodaTime.Text;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Notifications;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;

namespace Sprk.Bff.Api.Services.Rules.Evaluation;

/// <summary>
/// How finishing the present close of one Task stands (task 405as). The Task itself says what the close is: its person, outcome, day, moment and own id are not in here, only one value of all of them,
/// which says for which close the tries were counted.
/// </summary>
public sealed record RunCloseFinish
{
    /// <summary>The Task.</summary>
    public Guid TaskId { get; init; }

    /// <summary>The one value of the close (<see cref="ValueOf"/>): which close this is about, without its parts.</summary>
    public string? Close { get; init; }

    /// <summary>How often it was tried.</summary>
    public int Tries { get; init; }

    /// <summary>When the evaluation of the completion Action was last submitted, ISO 8601 UTC.</summary>
    public string? SubmittedAt { get; init; }

    /// <summary>Why nothing more is done for this close (a stable code); null while it waits.</summary>
    public string? Ended { get; init; }

    /// <summary>Whether a docketing administrator has to look at it.</summary>
    public bool Listed { get; init; }

    /// <summary>Whether <paramref name="other"/> is about the same close. A value that is missing or has another form is of no close, so it is never the same.</summary>
    internal bool IsSameCloseAs(RunCloseFinish other) => TaskId == other.TaskId && IsValue(Close) && string.Equals(Close, other.Close, StringComparison.Ordinal);

    /// <summary>
    /// The value of a close: <c>sha256:</c> and 64 lowercase hex digits over the Task, the person, the outcome, the day, the moment as the Task's provenance gives it, and the close's own id when it
    /// has one. The parts are hashed as a JSON array, so each has its own place and its own end, and one the Task does not give is told from every text. Only compared with the value of the close
    /// the Task has now.
    /// </summary>
    internal static string ValueOf(Guid taskId, TaskCloseRecord? close, string? at)
    {
        string?[] parts =
        [
            ValueScheme, taskId.ToString("D", CultureInfo.InvariantCulture), close?.ClosedBy.ToString("D", CultureInfo.InvariantCulture), close?.Outcome.ToString(),
            close?.ClosedOn.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), at, close?.CloseId?.ToString("D", CultureInfo.InvariantCulture),
        ];
        return ValuePrefix + Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(parts)));
    }

    /// <summary>Whether <paramref name="value"/> has the form <see cref="ValueOf"/> gives.</summary>
    internal static bool IsValue(string? value) =>
        value is not null && value.Length == ValuePrefix.Length + 64 && value.StartsWith(ValuePrefix, StringComparison.Ordinal) && value.AsSpan(ValuePrefix.Length).IndexOfAnyExcept("0123456789abcdef") < 0;

    private const string ValueScheme = "spaarke.rules.task-close/1";
    private const string ValuePrefix = "sha256:";
}

/// <summary>A trusted row of this kind as it was read, and the row version its next write is conditional on.</summary>
internal sealed record StoredCloseFinish(RunCloseFinish Finish, Guid RightId, string RowVersion, DateTime ModifiedOn)
{
    /// <summary>Whether the close still waits for its completion Action or for its evaluation.</summary>
    internal bool IsWaiting => Finish.Ended is null;
}

/// <summary>The rows of one read. <paramref name="Unusable"/>: the Tasks whose row is there and cannot be used. <paramref name="LeftOut"/>: there are others, or some that cannot be used.</summary>
internal sealed record CloseFinishPage(IReadOnlyList<StoredCloseFinish> Rows, IReadOnlySet<Guid> Unusable, bool LeftOut);

/// <summary>
/// The tries of a close that has no record of its own (spaarke-rules-engine-r1 task 405as): one row of the rules run kind per Task.
/// </summary>
/// <remarks>
/// <para><b>Key.</b> The Task's id alone, so the row is found from the Task, and a Task has one. Another close of the same Task takes the row over and starts at no tries.</para>
/// <para><b>It is no proof of a close.</b> A missing row hides none: the source finds closes by the Task. It holds the tries and the end, and the value of the close they belong to
/// (<see cref="RunCloseFinish.Close"/>). A row whose value is missing or has another form is another close's.</para>
/// <para><b>What is in it.</b> The Task, its right, the tries, a code and that value. No person, outcome, day, moment or close id, in no column.</para>
/// <para><b>Owner.</b> The Secure Record owner team, as for a candidate's entry: the source Action of the Task may be gone, and then no owner follows from it.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: the record of a close with a list (<see cref="RunCloseChoice"/>). (2) Extension: that one holds at least one Task that was left
/// out and is found by a close id; an ordinary close has neither. (3) Cost of doing nothing: the tries of a close have no limit, and nobody is told that one ended.</para>
/// </remarks>
public partial class RunRecorder
{
    /// <summary>The name prefix of such a row; the Task's id follows.</summary>
    internal const string CloseFinishNamePrefix = "Rules close finish ";

    private const string CloseFinishPassKeyPrefix = "close-finish|";

    /// <summary>In the error code column: the close waits.</summary>
    internal const string CloseFinishWaitingCode = "rules.close_finish.waiting";

    /// <summary>In the error code column: a docketing administrator has to look at it.</summary>
    internal const string CloseFinishListedCode = "rules.close_finish.listed";

    /// <summary>The most rows of one state that are read at once.</summary>
    internal const int MaxCloseFinishRows = 500;

    /// <summary>The most listed rows of a kind that are read for one answer, as many as the cases of the candidates' register (<see cref="MaxCandidateCases"/>).</summary>
    internal const int MaxListedCloses = 5_000;

    /// <summary>The id of the row of the Task <paramref name="taskId"/>.</summary>
    internal static Guid CloseFinishIdFor(Guid taskId) => RunIdFor(Guid.Empty, Guid.Empty, CloseFinishPassKey(taskId));

    private static string CloseFinishPassKey(Guid taskId) => $"{CloseFinishPassKeyPrefix}{taskId:N}";

    /// <summary>The rows that wait, those written longest ago first. A fault, and an answer that is not whole, are thrown.</summary>
    internal virtual async Task<CloseFinishPage> CloseFinishesWaitingAsync(CancellationToken ct)
    {
        var app = await OwnIdentityAsync(ct).ConfigureAwait(false);

        // One row more than is used, so that "there are others" is known.
        var query = CloseFinishRowsIn(CloseFinishWaitingCode, app, MaxCloseFinishRows + 1);
        query.AddOrder(ModifiedOnColumn, OrderType.Ascending);
        var rows = await RowsAsync(query, ct).ConfigureAwait(false);
        return await CloseFinishesAsync(rows.Take(MaxCloseFinishRows), rows.Count > MaxCloseFinishRows, app, ct).ConfigureAwait(false);
    }

    /// <summary>The rows a docketing administrator has to look at (<see cref="ListedRowsAsync"/>). A fault, and an answer that is not whole, are thrown.</summary>
    internal virtual async Task<CloseFinishPage> CloseFinishCasesAsync(CancellationToken ct)
    {
        var app = await OwnIdentityAsync(ct).ConfigureAwait(false);
        var (rows, more) = await ListedRowsAsync(most => CloseFinishRowsIn(CloseFinishListedCode, app, most), ct).ConfigureAwait(false);
        return await CloseFinishesAsync(rows, more, app, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// The rows of <paramref name="listed"/>, a query for at most so many without an order, a page after the other by id: who sees which of them is decided later, so none may stand in front of the
    /// others. At most <see cref="MaxListedCloses"/>; with that many there may be more.
    /// </summary>
    private async Task<(IReadOnlyList<Entity> Rows, bool More)> ListedRowsAsync(Func<int, QueryExpression> listed, CancellationToken ct)
    {
        var rows = new List<Entity>();
        bool whole;
        do
        {
            var query = listed(MaxCloseFinishRows);
            if (rows.Count > 0)
                query.Criteria.AddCondition(RunIdColumn, ConditionOperator.GreaterThan, rows[^1].Id);
            query.AddOrder(RunIdColumn, OrderType.Ascending);
            var page = await RowsAsync(query, ct).ConfigureAwait(false);
            rows.AddRange(page);
            whole = page.Count < MaxCloseFinishRows;
        }
        while (!whole && rows.Count < MaxListedCloses);

        return (rows, !whole);
    }

    /// <summary>The rows of the Tasks <paramref name="taskIds"/>, whatever their state. A fault, and an answer that is not whole, are thrown.</summary>
    internal async Task<CloseFinishPage> CloseFinishesOfAsync(IReadOnlyCollection<Guid> taskIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(taskIds);
        var taskOf = taskIds.Distinct().ToDictionary(CloseFinishIdFor);
        var rows = await RowsByIdAsync(taskOf.Keys, ct).ConfigureAwait(false);
        var app = await OwnIdentityAsync(ct).ConfigureAwait(false);
        return PageOf(rows, app, id => taskOf[id], more: false);
    }

    /// <summary>
    /// Which of <paramref name="actions"/>, each with its right, have an evaluation run this application wrote (<see cref="IsTrustedRunOf"/>). A fault, and an answer that is not whole, are thrown.
    /// </summary>
    internal async Task<IReadOnlySet<Guid>> EvaluatedActionsAsync(IReadOnlyCollection<(Guid Action, Guid Right)> actions, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actions);
        var runOf = actions.Distinct().ToDictionary(a => RunIdFor(a.Action, a.Right, EvaluateActionJobHandler.DefaultPassKey));
        var rows = await RowsByIdAsync(runOf.Keys, ct).ConfigureAwait(false);
        var app = await OwnIdentityAsync(ct).ConfigureAwait(false);
        return rows.Where(row => IsRulesRow(row) && IsTrustedRunOf(StoredOf(row, IntegrityOf(row, app)), runOf[row.Id].Action, runOf[row.Id].Right, EvaluateActionJobHandler.DefaultPassKey))
            .Select(row => runOf[row.Id].Action).ToHashSet();
    }

    /// <summary>
    /// Creates the row of a Task that has none; the row as it is then, or null when another run created it first. Any other fault is thrown.
    /// </summary>
    /// <exception cref="RulesRunOwnerRefusedException">The Secure Record owner team is not exactly one; nothing was written.</exception>
    internal async Task<StoredCloseFinish?> OpenCloseFinishAsync(RunCloseFinish finish, Guid rightId, IConfiguration configuration, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(finish);
        var runId = CloseFinishIdFor(finish.TaskId);
        var state = CloseFinishState(finish, rightId);
        if (!IsCloseFinish(runId, state) || !RunCloseFinish.IsValue(finish.Close))
            throw new ArgumentException("The row is not complete.", nameof(finish));

        try
        {
            await OpenSecureTeamRowAsync(state, $"{CloseFinishNamePrefix}{finish.TaskId:N}", finish.TaskId.ToString("N"), ProcessingJobType.RulesEvaluation, configuration, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (OutboxService.IsDuplicateRow(ex))
        {
            return null;
        }

        return await ReadCloseFinishAsync(finish.TaskId, ct).ConfigureAwait(false);
    }

    /// <summary>Stores <paramref name="next"/> over the row that was read; the row as it is then, or null when somebody wrote it in between or it is gone. Any other fault is thrown.</summary>
    internal async Task<StoredCloseFinish?> WriteCloseFinishAsync(StoredCloseFinish read, RunCloseFinish next, Guid rightId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(next);
        var runId = CloseFinishIdFor(next.TaskId);
        var state = CloseFinishState(next, rightId);
        if (next.TaskId != read.Finish.TaskId || !IsCloseFinish(runId, state))
            throw new ArgumentException("The row is not complete, or is another Task's.", nameof(next));
        try
        {
            await _entities.UpdateIfRowVersionMatchesAsync(RunEntity, runId, read.RowVersion, FinishFields(state), ct).ConfigureAwait(false);
        }
        catch (DBConcurrencyException)
        {
            return null;
        }
        catch (Exception ex) when (RecordContainerResolver.IsRecordNotFoundInChain(ex))
        {
            return null;
        }

        return await ReadCloseFinishAsync(next.TaskId, ct).ConfigureAwait(false);
    }

    private async Task<StoredCloseFinish?> ReadCloseFinishAsync(Guid taskId, CancellationToken ct) =>
        (await CloseFinishesOfAsync([taskId], ct).ConfigureAwait(false)).Rows.SingleOrDefault();

    private static QueryExpression CloseFinishRowsIn(string code, Guid app, int most)
    {
        var query = CloseFinishRowsCreatedBy(app, most);
        query.Criteria.AddCondition(ErrorCodeColumn, ConditionOperator.Equal, code);
        query.Criteria.AddCondition(ModifiedByColumn, ConditionOperator.Equal, app);
        query.Criteria.AddCondition(ModifiedOnBehalfByColumn, ConditionOperator.Null);
        return query;
    }

    private async Task<CloseFinishPage> CloseFinishesAsync(IEnumerable<Entity> rows, bool more, Guid app, CancellationToken ct)
    {
        // A row that somebody else changed is in no query of a state, and what it says is not known.
        var changed = CloseFinishRowsCreatedBy(app, 1);
        var other = changed.Criteria.AddFilter(LogicalOperator.Or);
        other.AddCondition(ModifiedByColumn, ConditionOperator.NotEqual, app);
        other.AddCondition(ModifiedOnBehalfByColumn, ConditionOperator.NotNull);
        var others = (await RowsAsync(changed, ct).ConfigureAwait(false)).Count > 0;
        if (others)
            _logger.LogError("[RULES-CLOSE] a row with the tries of a close was changed by somebody else; it is not used.");
        return PageOf(rows, app, taskOf: null, more: others || more);
    }

    private CloseFinishPage PageOf(IEnumerable<Entity> rows, Guid app, Func<Guid, Guid>? taskOf, bool more)
    {
        var used = new List<StoredCloseFinish>();
        var unusable = new HashSet<Guid>();
        foreach (var row in rows)
        {
            if (CloseFinishOf(row, app) is { } found)
            {
                used.Add(found);
                continue;
            }

            more = true;
            if (taskOf is not null)
                unusable.Add(taskOf(row.Id));
            _logger.LogError("[RULES-CLOSE] the row {RowId} with the tries of a close cannot be used.", row.Id);
        }

        return new CloseFinishPage(used, unusable, more);
    }

    private static QueryExpression CloseFinishRowsCreatedBy(Guid app, int most)
    {
        var query = new QueryExpression(RunEntity) { ColumnSet = new ColumnSet(ReadColumns), TopCount = most };
        query.Criteria.AddCondition(JobTypeColumn, ConditionOperator.Equal, (int)ProcessingJobType.RulesEvaluation);
        query.Criteria.AddCondition(NameColumn, ConditionOperator.BeginsWith, CloseFinishNamePrefix);
        query.Criteria.AddCondition(CreatedByColumn, ConditionOperator.Equal, app);
        query.Criteria.AddCondition(CreatedOnBehalfByColumn, ConditionOperator.Null);
        return query;
    }

    private Task<IReadOnlyList<Entity>> RowsByIdAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct) => RowsByIdAsync(_entities, ReadColumns, ids, ct);

    /// <summary>The rows with these ids. A fault, more rows than ids, and a row nobody asked for are thrown.</summary>
    private static async Task<IReadOnlyList<Entity>> RowsByIdAsync(IGenericEntityService entities, string[] columns, IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        var found = new List<Entity>();
        foreach (var some in ids.Chunk(CandidatePageSize))
        {
            var query = new QueryExpression(RunEntity) { ColumnSet = new ColumnSet(columns), TopCount = some.Length + 1 };
            query.Criteria.AddCondition(RunIdColumn, ConditionOperator.In, [.. some.Select(id => (object)id)]);
            var rows = await RowsAsync(entities, query, ct).ConfigureAwait(false);
            if (rows.Count > some.Length || rows.Any(row => !some.Contains(row.Id)))
                throw new InvalidOperationException("The read of rows by their ids answered others.");
            found.AddRange(rows);
        }

        return found;
    }

    private Task<IReadOnlyList<Entity>> RowsAsync(QueryExpression query, CancellationToken ct) => RowsAsync(_entities, query, ct);

    private static async Task<IReadOnlyList<Entity>> RowsAsync(IGenericEntityService entities, QueryExpression query, CancellationToken ct) =>
        (await entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false))?.Entities ?? throw new InvalidOperationException("The read of the run rows answered no result.");

    private async Task<Guid> OwnIdentityAsync(CancellationToken ct) =>
        await _entities.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false) is var app && app != Guid.Empty
            ? app
            : throw new InvalidOperationException("The application's own identity is not known.");

    private static bool IsRulesRow(Entity row) => row.GetAttributeValue<OptionSetValue>(JobTypeColumn)?.Value == (int)ProcessingJobType.RulesEvaluation;

    private RulesRunState CloseFinishState(RunCloseFinish finish, Guid rightId) => new()
    {
        RunId = CloseFinishIdFor(finish.TaskId),
        RightId = rightId,
        PassKey = CloseFinishPassKey(finish.TaskId),
        EvaluatedAt = RulesRunState.FormatInstant(Instant.FromDateTimeOffset(_time.GetUtcNow())),
        Status = RulesRunStatus.Completed,
        ErrorCode = finish.Listed ? CloseFinishListedCode : finish.Ended is null ? CloseFinishWaitingCode : null,
        CloseFinish = finish,
    };

    private static StoredCloseFinish? CloseFinishOf(Entity row, Guid app)
    {
        var stored = StoredOf(row, IntegrityOf(row, app));
        return stored.IsIntact && !stored.IsMarkedTampered && IsRulesRow(row) && stored.State is { } state && !string.IsNullOrWhiteSpace(stored.RowVersion) && IsCloseFinish(row.Id, state)
               && row.GetAttributeValue<DateTime?>(ModifiedOnColumn) is { } modifiedOn
            ? new StoredCloseFinish(state.CloseFinish!, state.RightId, stored.RowVersion, modifiedOn)
            : null;
    }

    /// <summary>Whether <paramref name="state"/> is such a row as this recorder writes it. Whether its value is one of a close is asked when it is compared (<see cref="RunCloseFinish.IsSameCloseAs"/>).</summary>
    private static bool IsCloseFinish(Guid runId, RulesRunState state) =>
        state is { Status: RulesRunStatus.Completed, CloseFinish: { Tries: >= 0 } finish } && state.RightId != Guid.Empty && finish.TaskId != Guid.Empty
        && !(finish.Listed && string.IsNullOrWhiteSpace(finish.Ended))
        && runId == CloseFinishIdFor(finish.TaskId) && IsIdentityOf(state, runId, Guid.Empty, state.RightId, CloseFinishPassKey(finish.TaskId))
        && (finish.SubmittedAt is not { } submitted || InstantPattern.ExtendedIso.Parse(submitted).Success);
}
