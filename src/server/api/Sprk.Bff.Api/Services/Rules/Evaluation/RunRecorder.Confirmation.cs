using System.Data;
using System.Globalization;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Rules.Execution;

namespace Sprk.Bff.Api.Services.Rules.Evaluation;

/// <summary>
/// spaarke-rules-engine-r1 task 409b (binding for 406, ip-contract-alignment 19.1; uac-r2): WHO confirmed a held intent, recorded where a person
/// cannot write. The confirmation is one <c>sprk_processingjob</c> row of the rules run kind, written by this application only (a person's role
/// holds Read on the table), whose <see cref="RulesRunState.Confirmation"/> names the caller's systemuser, the intent, the Task, the source Action
/// and the intent's rule version and plan hash at the time. The field provenance on the Task row is display only and is never read for this.
/// </summary>
/// <remarks>
/// <para>§11: <i>Existing</i> - this recorder's run row, its integrity proof (<see cref="IntegrityOf"/>) and its owner rule. <i>Extension</i> - no new
/// table or column: the row's id is deterministic over (Action, right, "confirm|intent|confirmer"), its name is <see cref="ConfirmationNamePrefix"/>
/// plus the intent id (the one lookup key), its result carries <see cref="RunConfirmation"/>. <i>Cost of doing nothing</i> - 406 could only
/// read the confirmer from a column anyone with Write on the event can PATCH, so a person could name themselves the confirmer.</para>
/// <para><b>Answering.</b> <see cref="ConfirmerOfAsync"/> answers from rows that pass <see cref="IntegrityOf"/> (created and last modified by this
/// application alone), are Completed, hold the confirmation of exactly this intent, and are still current: the Task row still carries the intent
/// key and rule version recorded, is still Confirmed, and its creating run still holds the recorded plan hash. Several current rows that name
/// the same user give that user; rows naming different users give null (never one of them). A stale row, a foreign row, or none gives null.</para>
/// </remarks>
public partial class RunRecorder
{
    /// <summary>The name prefix of a confirmation row; the intent id follows (the lookup key).</summary>
    internal const string ConfirmationNamePrefix = "Rules confirmation ";

    /// <summary>The most confirmation rows one lookup reads; a lookup that reaches it answers null (it cannot tell it saw them all).</summary>
    internal const int ConfirmationRowCap = 50;

    /// <summary>
    /// The pass key (and so the run id) of one person's confirmation of one intent AT one rule version and plan (uac-r2 F2-1c): a row resumed by a
    /// later attempt can never keep an earlier attempt's values, because a different plan or version is a different row.
    /// </summary>
    internal static string ConfirmationPassKey(RunConfirmation c) => $"confirm|{c.IntentId}|{c.RuleKey}|{c.RuleVersion}|{c.PlanHash}|{c.ConfirmedBy:N}";

    /// <summary>The columns a confirmation row is read with.</summary>
    private static readonly string[] ConfirmationColumns =
        [NameColumn, JobTypeColumn, StatusColumn, ResultColumn, CreatedByColumn, ModifiedByColumn, CreatedOnBehalfByColumn, ModifiedOnBehalfByColumn];

    /// <summary>
    /// Opens the record of <paramref name="confirmation"/> BEFORE the Task write (uac-r2 F2-1b): this recorder's own <see cref="StartAsync(RulesRunState, string, CancellationToken)"/>
    /// (the one create of the row, its owner rule and its integrity proof), leaving it InProgress, which never answers. The caller finishes it with
    /// <see cref="CompleteConfirmationAsync"/> ONLY when the write was <c>Written</c>; a refused or conflicted write leaves an open row and nothing else.
    /// </summary>
    /// <exception cref="RulesRunOwnerRefusedException">No owner resolved for the Action; nothing was written.</exception>
    /// <exception cref="RulesRunRefusedException">A row at the id is not this application's confirmation (left as it is).</exception>
    public virtual async Task<RulesRunState> BeginConfirmationAsync(Guid actionEventId, Guid rightId, RunConfirmation confirmation, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(confirmation);
        var passKey = ConfirmationPassKey(confirmation);
        var runId = RunIdFor(actionEventId, rightId, passKey);
        var now = _time.GetUtcNow();
        var seed = new RulesRunState
        {
            RunId = runId,
            ActionEventId = actionEventId,
            RightId = rightId,
            PassKey = passKey,
            AsOf = RulesRunState.FormatDate(NodaTime.LocalDate.FromDateTime(now.UtcDateTime)),
            EvaluatedAt = RulesRunState.FormatInstant(NodaTime.Instant.FromDateTimeOffset(now)),
            Confirmation = confirmation,
        };

        var start = await StartAsync(seed, runId.ToString("N"), ct).ConfigureAwait(false);
        if (!IsConfirmationOf(start.State, runId, actionEventId, rightId, passKey, confirmation))
        {
            throw new RulesRunRefusedException(runId, TamperedCode, "identity", markFailed: false);
        }

        // Task 405n: a row an earlier attempt opened takes this attempt's note, which is stored when the confirmation is completed.
        if (start.State.Status != RulesRunStatus.Completed)
        {
            start.State.Confirmation = confirmation;
        }

        return start.State;
    }

    /// <summary>Completes a record opened by <see cref="BeginConfirmationAsync"/> (a Completed row is left as it is). Only a Completed row answers.</summary>
    public virtual async Task CompleteConfirmationAsync(RulesRunState opened, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(opened);
        if (opened.Confirmation is null)
        {
            throw new ArgumentException("Not a confirmation record.", nameof(opened));
        }

        if (opened.Status != RulesRunStatus.Completed)
        {
            opened.Status = RulesRunStatus.Completed;
            await FinishAsync(opened, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The systemuser who confirmed <paramref name="intentId"/>, or null (never confirmed, not recorded by this application, stale, or two
    /// different people recorded). Fails closed on any unreadable row. Whatever the Task's provenance says is ignored.
    /// </summary>
    public virtual async Task<Guid?> ConfirmerOfAsync(string intentId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(intentId);
        try
        {
            return await ConfirmerCoreAsync(intentId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // uac-r2 F2-2: a fault (not a not-found) reading anything the answer rests on answers null for the whole call; never "that row is not current".
            _logger.LogWarning("[RULES-CONFIRMER] Intent {IntentId}: the confirmer lookup faulted ({ExceptionType}); answered null.", intentId, ex.GetType().Name);
            return null;
        }
    }

    private async Task<Guid?> ConfirmerCoreAsync(string intentId, CancellationToken ct)
    {
        var app = await _entities.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        var query = new QueryExpression(RunEntity)
        {
            ColumnSet = new ColumnSet(ConfirmationColumns),
            TopCount = ConfirmationRowCap,
            NoLock = false,
        };
        query.Criteria.AddCondition(NameColumn, ConditionOperator.Equal, ConfirmationNamePrefix + intentId);
        query.Criteria.AddCondition(JobTypeColumn, ConditionOperator.Equal, (int)ProcessingJobType.RulesEvaluation);

        var rows = await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
        if (rows.Entities.Count >= ConfirmationRowCap)
        {
            return null;
        }

        var snapshot = new ConfirmerSnapshot();
        var confirmers = new HashSet<Guid>();
        foreach (var row in rows.Entities)
        {
            if (IntegrityOf(row, app) != RunIntegrity.Intact
                || RulesRunState.TryParse(row.GetAttributeValue<string>(ResultColumn)) is not { Status: RulesRunStatus.Completed, Confirmation: { } confirmation } state
                || !string.Equals(confirmation.IntentId, intentId, StringComparison.Ordinal)
                || !IsConfirmationOf(state, row.Id, state.ActionEventId, state.RightId, ConfirmationPassKey(confirmation), confirmation))
            {
                continue;
            }

            if (confirmation.ConfirmedBy != Guid.Empty && await IsCurrentAsync(confirmation, state.ActionEventId, snapshot, ct).ConfigureAwait(false))
            {
                confirmers.Add(confirmation.ConfirmedBy);
            }
        }

        return confirmers.Count == 1 ? confirmers.Single() : null;
    }

    private static bool IsConfirmationOf(RulesRunState? state, Guid runId, Guid actionEventId, Guid rightId, string passKey, RunConfirmation expected) =>
        state is { Confirmation: { } stored } && state.RunId == runId && state.ActionEventId == actionEventId && state.RightId == rightId
        && string.Equals(state.PassKey, passKey, StringComparison.Ordinal) && stored.ConfirmedBy == expected.ConfirmedBy
        && string.Equals(stored.IntentId, expected.IntentId, StringComparison.Ordinal) && stored.TaskId == expected.TaskId
        && string.Equals(stored.RuleKey, expected.RuleKey, StringComparison.Ordinal) && string.Equals(stored.RuleVersion, expected.RuleVersion, StringComparison.Ordinal)
        && string.Equals(stored.PlanHash, expected.PlanHash, StringComparison.Ordinal);

    /// <summary>
    /// What one lookup read: each distinct Task and each distinct creating run exactly ONCE (uac-r2 pass 2 K2), so every row is judged against the same
    /// snapshot even if a person flips a column natively during the lookup. A fault propagates (and is never cached as "not current").
    /// </summary>
    private sealed class ConfirmerSnapshot
    {
        public Dictionary<Guid, Entity?> Tasks { get; } = new();

        public Dictionary<Guid, string?> PlanHashes { get; } = new();
    }

    /// <summary>
    /// The intent is still the one confirmed: the Task row carries the recorded intent key and rule version, is still Confirmed, and the run it was
    /// created by still holds the recorded plan hash. Re-opened, restamped, re-planned or deleted: not current. A fault is not "not current" (it propagates).
    /// </summary>
    private async Task<bool> IsCurrentAsync(RunConfirmation confirmation, Guid actionEventId, ConfirmerSnapshot snapshot, CancellationToken ct)
    {
        if (!snapshot.Tasks.TryGetValue(confirmation.TaskId, out var task))
        {
            try
            {
                task = await _entities.RetrieveAsync(ActionEntity, confirmation.TaskId,
                    EngineRowSeal.With(EngineEventColumns.ConfirmationState, EngineEventColumns.RunId), ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (RecordContainerResolver.IsRecordNotFoundInChain(ex))
            {
                task = null;
            }

            snapshot.Tasks[confirmation.TaskId] = task;
        }

        // Task 405h: only a verified row says which intent, rule and Action it is of.
        if (task is null
            || EngineRowSeal.VerifyAndLog(task, await _entities.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false), _logger, "confirmation record").Verified is not { } own
            || !string.Equals(own.IntentKey, confirmation.IntentId, StringComparison.Ordinal)
            || !string.Equals(own.RuleVersion, confirmation.RuleVersion, StringComparison.Ordinal)
            || !string.Equals(own.RuleKey, confirmation.RuleKey, StringComparison.Ordinal)
            || own.SourceActionId != actionEventId
            || task.GetAttributeValue<OptionSetValue>(EngineEventColumns.ConfirmationState)?.Value != (int)EngineConfirmationState.Confirmed)
        {
            return false;
        }

        if (confirmation.PlanHash is null)
        {
            return true;
        }

        if (!Guid.TryParse(task.GetAttributeValue<string>(EngineEventColumns.RunId), out var creatingRun))
        {
            return false;
        }

        if (!snapshot.PlanHashes.TryGetValue(creatingRun, out var planHash))
        {
            try
            {
                var run = await ReadAsync(creatingRun, ct).ConfigureAwait(false);
                planHash = run is { IsIntact: true } && !run.IsMarkedTampered ? run.State?.PlanHash : null;
            }
            catch (RulesRunRefusedException)
            {
                // A row at the run's id that is not a rules run written by this application: the data says not current (a fault would propagate).
                planHash = null;
            }

            snapshot.PlanHashes[creatingRun] = planHash;
        }

        return string.Equals(planHash, confirmation.PlanHash, StringComparison.Ordinal);
    }

    private static string? Text(Entity row, string column) => row.GetAttributeValue<object>(column) switch
    {
        null => null,
        string text => text,
        int number => number.ToString(CultureInfo.InvariantCulture),
        long number => number.ToString(CultureInfo.InvariantCulture),
        var other => other.ToString(),
    };
}
