using System.Globalization;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using NodaTime.Text;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Spaarke.Rules.Evaluation.Cycles;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Closures;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;

namespace Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;

/// <summary>
/// spaarke-rules-engine-r1 task 405ad (rule 15): the engine's answer to IP's question "is a Task of this renewal period being closed by a person right now?"
/// (<see cref="IIpRenewalCloseInProgress"/>), asked before a person closes the period by hand. It replaces IP's default, which cannot tell.
/// </summary>
/// <remarks>
/// <para><b>What it rests on.</b> The period's due and grace Tasks: verified rows (<see cref="EngineRowSeal.Verify"/>) of the right whose sealed member key names
/// the period, whatever rule or Action made them, as a Task's close reads the period. Then each Task's own closure record, by its derived id
/// (<see cref="RunRecorder.ReadOpenClosuresAsync"/>). The person and the time come from the record: it is opened by the close it names, and that is replaced only
/// by the write that completes it.</para>
/// <para><b>InProgress</b>: an open record that a close can still finish (<see cref="CanStillFinish"/>). <b>None</b>: no such record. <b>Unavailable</b>: a fault, a record
/// or a Task of the period that is not verified, or a question that is not about one period's row. It writes nothing and does not ask the renewals switch: a record that was
/// opened stays open when the switch is turned.</para>
/// <para><b>A started close that nobody can finish</b> is not in progress, or the period could never be closed. That is so when the Task is closed and is not Completed with
/// the record's own outcome and date: a close writes an open Task only, conditional on the version it read, and a repeat finishes a record only when the Task holds exactly
/// what the record says. A deleted Task is not among the period's rows, and a close of it writes nothing. A Task that is still open can always be finished, or be closed another
/// way, by anybody who may write it. A Task that is reopened later is a new state for a new question; the outcome on IP's row then decides, as for any later close.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="EngineRenewalTaskConfirmation"/>, about one Task that is closed already, and
/// <c>RenewalPeriodTaskGuard</c>, about one planned Task before it is created. (2) Extension: IP owns the interface and asks the engine for an implementation of it.
/// (3) Cost of doing nothing: IP's default answer is Unavailable, so no person can close a period.</para>
/// </remarks>
internal sealed class EngineRenewalCloseInProgress(IGenericEntityService dataverse, RunRecorder runs, ILogger<EngineRenewalCloseInProgress> logger)
    : IIpRenewalCloseInProgress
{
    /// <summary>The rows one read asks for; every page is read.</summary>
    internal const int PageSize = 500;

    private static readonly string[] TaskColumns = EngineRowSeal.With(
        CreateTaskHandler.NameColumn, EngineEventColumns.CompletionOutcome, EventStateColumns.StatusCode, EventStateColumns.CompletedDate);

    /// <inheritdoc />
    public async Task<IpRenewalCloseInProgressAnswer> ReadAsync(Guid renewalId, Guid rightId, int periodNumber, CancellationToken ct)
    {
        try
        {
            // The row's id is derived from the right and the period. Another id is not this period's row, or is a design item's, whose Tasks are not known by the period.
            if (rightId == Guid.Empty || periodNumber is < 1 or > IpRenewalRowId.MaxPeriod
                || renewalId != IpRenewalRowId.RowIdOf(rightId, designItemId: null, periodNumber))
            {
                return Unavailable("arguments");
            }

            if (await TasksOfAsync(rightId, periodNumber, ct).ConfigureAwait(false) is not { } tasks)
                return Unavailable("task_unverified");

            var started = new List<IpRenewalCloseInProgressAnswer.InProgress>();
            foreach (var (task, record) in await runs.ReadOpenClosuresAsync(rightId, tasks, ct).ConfigureAwait(false))
            {
                if (task.Row.GetAttributeValue<OptionSetValue>(EventStateColumns.StatusCode)?.Value is not { } status)
                    return Unavailable("task_status");
                if (!CanStillFinish(task.Row, status, record.Closure))
                    continue;
                if (record.Closure.ClosedBy == Guid.Empty || record.State.EvaluatedAt is not { } at || InstantPattern.ExtendedIso.Parse(at) is not { Success: true } since)
                    return Unavailable("closure_record_incomplete");

                started.Add(new IpRenewalCloseInProgressAnswer.InProgress(
                    task.EventId, task.Row.GetAttributeValue<string>(CreateTaskHandler.NameColumn) ?? string.Empty, record.Closure.ClosedBy, since.Value.ToDateTimeOffset()));
            }

            // Of several (the due and the grace Task), the close that was started first, and of two at the same moment the lower Task id. Once it is finished, the next question
            // names the other one.
            return started.OrderBy(s => s.Since).ThenBy(s => s.TaskId).FirstOrDefault() is { } first ? first : new IpRenewalCloseInProgressAnswer.None();
        }
        catch (RulesRunRefusedException)
        {
            return Unavailable("closure_record_untrusted");
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return Unavailable(ex.GetType().Name); // the type, never the message (ADR-015)
        }

        IpRenewalCloseInProgressAnswer.Unavailable Unavailable(string reason)
        {
            logger.LogWarning("[RULES-RENEWAL] Renewal {RenewalId}: whether a Task of period {Period} is being closed cannot be told ({Reason}).", renewalId, periodNumber, reason);
            return new IpRenewalCloseInProgressAnswer.Unavailable();
        }
    }

    /// <summary>
    /// Whether a close can still finish <paramref name="open"/>, the open record of <paramref name="task"/>: the Task is open work, or it is Completed with the outcome and the
    /// date of the record, which a repeat by the same person finishes (<c>ClosureService.ResumeRenewalAsync</c>). For any other closed Task no close, whoever makes it, writes
    /// the record.
    /// </summary>
    private static bool CanStillFinish(Entity task, int status, RunClosure open) =>
        EventStatusCode.IsOpenWork(status)
        || (status == EventStatusCode.Completed
            && string.Equals(open.Outcome, nameof(ContentCompletionOutcome.Completed), StringComparison.Ordinal)
            && task.GetAttributeValue<OptionSetValue>(EngineEventColumns.CompletionOutcome)?.Value == CompletionOutcomeChoice.Of(ContentCompletionOutcome.Completed)
            && ClosureService.StoredCloseDate(task, EventStatusCode.Completed) is { } closedOn
            && string.Equals(closedOn.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), open.CompletedOn, StringComparison.Ordinal));

    /// <summary>
    /// The verified due and grace Tasks of the period, whatever their state, or null when a row this application created may be one of them and is not verified. Every engine row of the
    /// right is read, because a row that is not verified may name another member than it was made for. A row this application did not create is no engine Task,
    /// and has no closure record. A fault, or an answer that is not whole, is thrown.
    /// </summary>
    private async Task<IReadOnlyList<VerifiedEngineRow>?> TasksOfAsync(Guid rightId, int period, CancellationToken ct)
    {
        var app = await dataverse.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        if (app == Guid.Empty)
            throw new InvalidOperationException("The application's own identity is not known.");

        var tasks = new List<VerifiedEngineRow>();
        string? cookie = null;
        for (var page = 1; ; page++)
        {
            var query = new QueryExpression(EngineEventColumns.Table)
            {
                ColumnSet = new ColumnSet(TaskColumns),
                PageInfo = new PagingInfo { PageNumber = page, Count = PageSize, PagingCookie = cookie },
            };
            query.Criteria.AddCondition(EngineEventColumns.EngineRight, ConditionOperator.Equal, rightId);
            query.AddOrder($"{EngineEventColumns.Table}id", OrderType.Ascending);
            var answer = await dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)
                         ?? throw new InvalidOperationException("The period's Tasks read answered no result.");

            foreach (var row in answer.Entities)
            {
                var verdict = EngineRowSeal.Verify(row, app);
                if (verdict.Verified is { } own)
                {
                    if (own.RightId == rightId && RenewalTaskMember.DueOrGracePeriodOf(own.MemberKey) == period)
                        tasks.Add(own);
                }
                else if (EngineTaskRow.IsAppCreated(row, app) && MayBeOf(row, period))
                {
                    EngineRowSeal.LogRefused(logger, row.Id, verdict.Reason, "close in progress");
                    return null;
                }
            }

            if (!answer.MoreRecords)
                return tasks;
            if (answer.Entities.Count == 0)
                throw new InvalidOperationException("The period's Tasks read announced a further page and returned an empty one.");
            cookie = answer.PagingCookie;
        }
    }

    /// <summary>
    /// Whether a row that is not verified may be the period's due or grace Task: it names one, or its intent key is the one of such a Task under the Action it names. It only ever
    /// turns an answer into Unavailable.
    /// </summary>
    private static bool MayBeOf(Entity row, int period)
    {
        if (RenewalTaskMember.DueOrGracePeriodOf(row.GetAttributeValue<string>(EngineEventColumns.MemberKey)) == period)
            return true;
        return row.GetAttributeValue<EntityReference>(EngineEventColumns.SourceAction) is { } action
               && int.TryParse(row.GetAttributeValue<string>(EngineEventColumns.RuleVersion), NumberStyles.None, CultureInfo.InvariantCulture, out var version)
               && new[] { CycleMemberKeys.DuePart, CycleMemberKeys.GracePart }.Any(part => EngineTaskRow.CreatingVersionOf(row.GetAttributeValue<string>(EngineEventColumns.IntentKey), action.Id,
                   row.GetAttributeValue<string>(EngineEventColumns.RuleKey), version, CycleMemberKeys.Of(period, part)) is not null);
    }
}
