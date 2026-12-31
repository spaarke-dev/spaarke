using System.Globalization;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Bulk;
using Spaarke.Dataverse.Onboarding;
using Spaarke.Scheduling;

namespace Sprk.Bff.Api.Services.Signals;

/// <summary>
/// The baseline pass (spaarke-data-onboarding-r1 task 041; rules agreed with ontology-r1, 2026-12-31): takes the conditions that hold already
/// as the starting point, so that releasing an import batch, or clearing a record's Don't Monitor flag, does not raise a Signal for each of
/// them. Two scopes, one path (<see cref="SignalReevaluationJob.BaselinePolicyAsync"/>): <see cref="BaselineBatchAsync"/> and
/// <see cref="BaselineRecordAsync"/>.
/// </summary>
/// <remarks>
/// <para><b>What it writes.</b> A Signal that is closed as Baselined from the start, for each hit that is not live: no Work Item, no Decision
/// Record. It changes no other Signal, and it neither moves the batch nor touches the flag.</para>
/// <para><b>Live.</b> Decide lane: the subject is live and, when the hit has dated witnesses, at least one of them is. Do lane and Threshold: the
/// subject alone. A row outside the scope is live. A Do item due before today (UTC) is baselined and listed; one due today or later stays live
/// where the trigger policy says so.</para>
/// <para><b>Lease.</b> The nightly run holds no lease per policy, only the scheduler's lease of its job for the whole run. The pass takes that
/// same lease, so the two never run together; a scheduled run that falls due meanwhile is skipped by the scheduler. Event triggers and the
/// re-evaluation after a publish take no lease: the key of a Signal's episode decides between them and a pass.</para>
/// <para><b>No registration.</b> Nothing calls it yet; the first caller (task 045) registers it.</para>
/// <para>§11: <i>Existing</i> - <see cref="SignalReevaluationJob"/> evaluates every policy, but with no batch or record of its own and it raises.
/// <i>Extension</i> - a scheduled job may not depend on the lease (Enforced by: <c>WorkloadPlacementGuardTests</c>), and which hits are live is a
/// question of the import, not of the rules. <i>Cost of doing nothing</i> - a release or a cleared flag floods the worklists.</para>
/// </remarks>
public sealed class SignalBaseline
{
    /// <summary>The batch does not exist.</summary>
    public const string BatchNotFound = "batch_not_found";

    /// <summary>The batch is not in Baselining.</summary>
    public const string BatchNotBaselining = "batch_not_baselining";

    /// <summary>The policy, its hash as the caller has it and the hash stored on the batch are not all the same.</summary>
    public const string TriggerPolicyChanged = "trigger_policy_changed";

    /// <summary>The enabled policies could not be read to the end.</summary>
    public const string PoliciesIncomplete = "policies_incomplete";

    /// <summary>A policy could not be baselined; <see cref="SignalBaselineResult.PolicyCode"/> names it.</summary>
    public const string PolicyFailed = "policy_failed";

    /// <summary>The lease could not be asked for.</summary>
    public const string LeaseUnavailable = "lease_unavailable";

    /// <summary>How long the lease lives when its holder dies. Renewed before a write, a third of this at the latest after the last time.</summary>
    internal static readonly TimeSpan LeaseDuration = TimeSpan.FromMinutes(15);

    private readonly SignalReevaluationJob _job;
    private readonly SignalEvaluator _evaluator;
    private readonly IGenericEntityService _entities;
    private readonly ImportBatchStore _batches;
    private readonly IScheduledJobLease _lease;
    private readonly TimeProvider _time;
    private readonly ILogger<SignalBaseline> _logger;

    public SignalBaseline(
        SignalReevaluationJob job, SignalEvaluator evaluator, IGenericEntityService entities, ImportBatchStore batches, IScheduledJobLease lease,
        TimeProvider time, ILogger<SignalBaseline> logger)
    {
        _job = job ?? throw new ArgumentNullException(nameof(job));
        _evaluator = evaluator ?? throw new ArgumentNullException(nameof(evaluator));
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _batches = batches ?? throw new ArgumentNullException(nameof(batches));
        _lease = lease ?? throw new ArgumentNullException(nameof(lease));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Evaluates each enabled Signal policy once with the rows of <paramref name="batchId"/> counting, and baselines the hits that are not live.
    /// Repeating it, with the same cursor or from the start, writes nothing twice.
    /// </summary>
    /// <param name="policy">The batch's trigger policy.</param>
    /// <param name="policyHash">The hash the caller works with; it must be the policy's and the one stored on the batch.</param>
    /// <param name="cursor">Null to start; otherwise <see cref="SignalBaselineResult.Cursor"/> of the call before.</param>
    /// <param name="cap">The most Signals this call writes, from 1.</param>
    /// <param name="codeColumns">For each code column of the policy that is a lookup: the column of the table it refers to that holds the
    /// code, as the batch's mapping version names it (the code list's match column). A lookup value without an entry fails the pass.</param>
    /// <exception cref="SignalEvaluationRefusedException">The run's reads are not proven; nothing was written.</exception>
    public Task<SignalBaselineResult> BaselineBatchAsync(
        ImportTriggerPolicy policy, string policyHash, Guid batchId, string? cursor, int cap,
        IReadOnlyDictionary<(string Table, string Column), string> codeColumns, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentException.ThrowIfNullOrWhiteSpace(policyHash);
        ArgumentOutOfRangeException.ThrowIfLessThan(cap, 1);
        ArgumentNullException.ThrowIfNull(codeColumns);
        if (batchId == Guid.Empty) throw new ArgumentException("batchId must not be Guid.Empty.", nameof(batchId));

        return UnderLeaseAsync(async held =>
        {
            var batch = await _batches.ReadAsync(batchId, extraColumns: null, ct).ConfigureAwait(false);
            var refusal = batch is null ? BatchNotFound
                : batch.Status != ImportBatchStatus.Baselining ? BatchNotBaselining
                : !IsHash(policy.Hash, policyHash) || !IsHash(batch.TriggerPolicyHash, policyHash) ? TriggerPolicyChanged
                : null;
            if (refusal is not null)
            {
                _logger.LogWarning("Baseline pass of import batch {ImportBatchId} was refused ({Reason}); nothing was evaluated.", batchId, refusal);
                return new SignalBaselineResult(SignalBaselineOutcome.Refused, refusal);
            }

            var run = await _evaluator.BeginRunAsync(ct, alsoCounted: batchId).ConfigureAwait(false);
            var scope = new BatchScope(_entities, held, policy, batchId, codeColumns, Today());
            var result = await PassAsync(run, scope, cursor, cap, ct).ConfigureAwait(false);
            _logger.LogInformation(
                "Baseline pass of import batch {ImportBatchId}: {Outcome} {Reason} {PolicyCode}; baselined={Baselined} willRaise={WillRaise} " +
                "refused={Refused} pastDue={PastDue}.",
                batchId, result.Outcome, result.Reason, result.PolicyCode, result.Baselined, result.WillRaise, result.Refused, result.PastDue.Count);
            return result;
        }, ct);
    }

    /// <summary>
    /// Baselines what would raise once the Don't Monitor flag of one record is cleared: the policies are evaluated as if that one record were
    /// not flagged, for the subjects that depend on it only. A record that is not flagged is left alone. The flag stays as it is: the caller
    /// clears it afterwards.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="table"/> has no Don't Monitor flag, or <paramref name="id"/> is empty.</exception>
    /// <exception cref="SignalEvaluationRefusedException">The run's reads are not proven; nothing was written.</exception>
    public Task<SignalBaselineResult> BaselineRecordAsync(string table, Guid id, CancellationToken ct = default)
    {
        if (!SignalEvaluator.HasFlag(table)) throw new ArgumentException($"'{table}' has no Don't Monitor flag.", nameof(table));
        if (id == Guid.Empty) throw new ArgumentException("id must not be Guid.Empty.", nameof(id));

        return UnderLeaseAsync(async held =>
        {
            var record = (Table: table, Id: id);
            var run = await _evaluator.BeginRunAsync(ct, despiteFlag: record).ConfigureAwait(false);
            // Its conditions count already, so its new ones are real work and not a starting point.
            var leftOut = await _evaluator.LeftOutAsync(run, table, [id], dueColumn: null, ct).ConfigureAwait(false);
            if (!leftOut.Any(row => row.Verdict == SignalGuardVerdict.Flagged))
            {
                return new SignalBaselineResult(SignalBaselineOutcome.Completed);
            }

            var result = await PassAsync(run, new RecordScope(_evaluator, held, record, Today()), cursor: null, int.MaxValue, ct).ConfigureAwait(false);
            _logger.LogInformation(
                "Baseline pass of {Table} {RecordId}: {Outcome} {Reason} {PolicyCode}; baselined={Baselined} willRaise={WillRaise} refused={Refused}.",
                table, id, result.Outcome, result.Reason, result.PolicyCode, result.Baselined, result.WillRaise, result.Refused);
            return result;
        }, ct);
    }

    private DateTime Today() => _time.GetUtcNow().UtcDateTime.Date;

    private static bool IsHash(string? stored, string asked) => string.Equals(stored?.Trim(), asked.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>The policies in the order of their codes, from <paramref name="cursor"/> on. It stops at the first that fails, so nobody confirms
    /// a count that leaves one out.</summary>
    private Task<SignalBaselineResult> PassAsync(SignalEvaluationRun run, Scope scope, string? cursor, int cap, CancellationToken ct) =>
        run.WriteAsync(async token =>
        {
            var enabled = await _job.ReadEnabledPoliciesAsync(token).ConfigureAwait(false);
            if (!enabled.IsComplete)
            {
                return new SignalBaselineResult(SignalBaselineOutcome.Failed, PoliciesIncomplete);
            }

            var total = new SignalBaselineResult(SignalBaselineOutcome.Completed);
            var pastDue = new List<SignalBaselineItem>();
            foreach (var policy in enabled.Policies.Where(p => cursor is null || StringComparer.OrdinalIgnoreCase.Compare(p.Code, cursor) >= 0))
            {
                token.ThrowIfCancellationRequested();
                scope.PastDue.Clear();
                var part = await _job.BaselinePolicyAsync(policy, run, scope, cap - total.Baselined, token).ConfigureAwait(false);
                total = total with { Baselined = total.Baselined + part.Baselined, Refused = total.Refused + part.Refused };
                if (scope.LeaseLost)
                {
                    return total with { Outcome = SignalBaselineOutcome.Busy, PolicyCode = policy.Code, Cursor = policy.Code, PastDue = pastDue };
                }

                switch (part.State)
                {
                    case PolicyBaselineState.Failed:
                        return total with
                        {
                            Outcome = SignalBaselineOutcome.Failed, Reason = PolicyFailed, PolicyCode = policy.Code, Cursor = policy.Code, PastDue = pastDue,
                        };
                    case PolicyBaselineState.More:
                        // The refused hits of this policy are met again, so they are counted when it is done.
                        return total with
                        {
                            Outcome = SignalBaselineOutcome.More, Refused = total.Refused - part.Refused, Cursor = policy.Code, PastDue = pastDue,
                        };
                    case PolicyBaselineState.Done:
                        total = total with { WillRaise = total.WillRaise + part.WillRaise };
                        pastDue.AddRange(scope.PastDue.Select(row => new SignalBaselineItem(policy.Code, row.Table, row.Id)));
                        break;
                }
            }

            return total with { PastDue = pastDue };
        }, ct);

    private async Task<SignalBaselineResult> UnderLeaseAsync(Func<HeldLease, Task<SignalBaselineResult>> pass, CancellationToken ct)
    {
        ScheduledJobLeaseGrant grant;
        try
        {
            grant = await _lease.TryAcquireAsync(SignalReevaluationJob.JobIdConstant, occurrenceUtc: null, LeaseDuration, ct).ConfigureAwait(false);
        }
        catch (ScheduledJobLeaseUnavailableException ex)
        {
            _logger.LogError(ex, "Baseline pass: the lease of the Signal evaluation could not be asked for; nothing was evaluated.");
            return new SignalBaselineResult(SignalBaselineOutcome.Failed, LeaseUnavailable);
        }

        if (grant is not { Status: ScheduledJobLeaseStatus.Granted, Token: { } token })
        {
            return new SignalBaselineResult(SignalBaselineOutcome.Busy);
        }

        try
        {
            return await pass(new HeldLease(_lease, token, _time)).ConfigureAwait(false);
        }
        finally
        {
            try
            {
                await _lease.ReleaseAsync(SignalReevaluationJob.JobIdConstant, token, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Baseline pass: the lease could not be released; it expires within {Duration}.", LeaseDuration);
            }
        }
    }

    private sealed class HeldLease(IScheduledJobLease lease, string token, TimeProvider time)
    {
        private DateTimeOffset _confirmed = time.GetUtcNow();

        public bool Lost { get; private set; }

        public async Task KeepAsync(CancellationToken ct)
        {
            if (!Lost && time.GetUtcNow() - _confirmed < LeaseDuration / 3) return;
            var asked = time.GetUtcNow();
            if (Lost || !await lease.RenewAsync(SignalReevaluationJob.JobIdConstant, token, LeaseDuration, ct).ConfigureAwait(false))
            {
                Lost = true;
                throw new InvalidOperationException("The lease of the Signal evaluation was lost; the baseline pass writes nothing more.");
            }

            _confirmed = asked;
        }
    }

    private abstract class Scope(HeldLease lease, DateTime today) : ISignalBaselineScope
    {
        /// <summary>The past-due Do items of the policy asked about last.</summary>
        public HashSet<(string Table, Guid Id)> PastDue { get; } = new();

        public bool LeaseLost => lease.Lost;

        public Task BeforeWriteAsync(CancellationToken ct) => lease.KeepAsync(ct);

        public abstract Task<IReadOnlyList<Guid>?> SubjectsAsync(SignalEvaluationPolicy policy, CancellationToken ct);

        public async Task<IReadOnlySet<Guid>> NotLiveAsync(SignalEvaluationPolicy policy, IReadOnlyList<SignalHit> hits, CancellationToken ct)
        {
            var notLive = new HashSet<Guid>();
            var undecided = new List<SignalHit>();
            foreach (var table in hits.GroupBy(h => h.SubjectEntity, StringComparer.Ordinal))
            {
                var own = await RowsOfScopeAsync(table.Key, table.Select(h => h.SubjectId), ct).ConfigureAwait(false);
                foreach (var hit in table)
                {
                    var isOwn = own.TryGetValue(hit.SubjectId, out var isLive);
                    if (policy.Lane == SignalWriter.LaneDo)
                    {
                        if (!isOwn) continue;
                        if (hit.DueDate is { } past && past < today)
                        {
                            notLive.Add(hit.SubjectId);
                            PastDue.Add((hit.SubjectEntity, hit.SubjectId));
                        }
                        else if (!isLive && !(hit.DueDate is not null && OpenFutureDoItemsAreLive(hit.SubjectEntity)))
                        {
                            notLive.Add(hit.SubjectId);
                        }
                    }
                    else if (isOwn && !isLive)
                    {
                        notLive.Add(hit.SubjectId);
                    }
                    else if (hit.Witnesses.Any(w => w.Date is not null))
                    {
                        undecided.Add(hit);
                    }
                }
            }

            var notLiveWitnesses = new HashSet<(string, Guid)>();
            foreach (var table in undecided.SelectMany(h => h.Witnesses).Where(w => w.Date is not null).GroupBy(w => w.Table, StringComparer.Ordinal))
            {
                var own = await RowsOfScopeAsync(table.Key, table.Select(w => w.Id), ct).ConfigureAwait(false);
                notLiveWitnesses.UnionWith(own.Where(row => !row.Value).Select(row => (table.Key, row.Key)));
            }

            notLive.UnionWith(undecided
                .Where(h => h.Witnesses.Where(w => w.Date is not null).All(w => notLiveWitnesses.Contains((w.Table, w.Id))))
                .Select(h => h.SubjectId));
            return notLive;
        }

        /// <summary>Those of <paramref name="ids"/> that belong to the scope, and whether each is live. The others are live.</summary>
        protected abstract Task<IReadOnlyDictionary<Guid, bool>> RowsOfScopeAsync(string table, IEnumerable<Guid> ids, CancellationToken ct);

        /// <summary>Whether a Do item of <paramref name="table"/> that is not past due stays live although its row is not.</summary>
        protected abstract bool OpenFutureDoItemsAreLive(string table);
    }

    /// <summary>One flagged record: it is not live, wherever it counts.</summary>
    private sealed class RecordScope(SignalEvaluator evaluator, HeldLease lease, (string Table, Guid Id) record, DateTime today) : Scope(lease, today)
    {
        public override async Task<IReadOnlyList<Guid>?> SubjectsAsync(SignalEvaluationPolicy policy, CancellationToken ct) =>
            await evaluator.SubjectsDependingOnAsync(policy, record, ct).ConfigureAwait(false);

        protected override Task<IReadOnlyDictionary<Guid, bool>> RowsOfScopeAsync(string table, IEnumerable<Guid> ids, CancellationToken ct) =>
            Task.FromResult<IReadOnlyDictionary<Guid, bool>>(
                ids.Distinct().Where(id => table == record.Table && id == record.Id).ToDictionary(id => id, _ => false));

        /// <summary>The default of a trigger policy, which a record alone does not have (<see cref="ImportTriggerPolicy.OpenFutureDoLaneLive"/>).</summary>
        protected override bool OpenFutureDoItemsAreLive(string table) => true;
    }

    /// <summary>The rows of one batch, judged by its trigger policy.</summary>
    private sealed class BatchScope(
        IGenericEntityService entities, HeldLease lease, ImportTriggerPolicy policy, Guid batchId,
        IReadOnlyDictionary<(string Table, string Column), string> codeColumns, DateTime today) : Scope(lease, today)
    {
        // A row's answer does not change within a pass.
        private readonly Dictionary<(string Table, Guid Id), bool?> _live = new();
        private readonly Dictionary<(string Table, string Column, Guid Id), string?> _codes = new();

        public override Task<IReadOnlyList<Guid>?> SubjectsAsync(SignalEvaluationPolicy signalPolicy, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<Guid>?>(null);

        protected override bool OpenFutureDoItemsAreLive(string table) => policy.OpenFutureDoLaneLive(table);

        protected override async Task<IReadOnlyDictionary<Guid, bool>> RowsOfScopeAsync(string table, IEnumerable<Guid> ids, CancellationToken ct)
        {
            var asked = ids.Distinct().ToList();
            if (!MigrationGuard.LandingTables.Contains(table))
            {
                return new Dictionary<Guid, bool>(); // an import writes no row of it
            }

            var columns = policy.Columns.ColumnsOf(table);
            foreach (var chunk in asked.Where(id => !_live.ContainsKey((table, id))).Chunk(SignalEvaluator.PageSize))
            {
                var rows = await ReadAsync(table, chunk, [LandingColumns.ImportBatch, .. columns?.Keys ?? []], ct).ConfigureAwait(false);
                var own = rows.Where(row => row.GetAttributeValue<EntityReference>(LandingColumns.ImportBatch)?.Id == batchId).ToList();
                foreach (var row in rows) _live[(table, row.Id)] = null;
                if (columns is null)
                {
                    foreach (var row in own) _live[(table, row.Id)] = false; // the policy's default for a table it does not name
                    continue;
                }

                await ReadCodesAsync(table, own, columns, ct).ConfigureAwait(false);
                foreach (var row in own)
                {
                    _live[(table, row.Id)] = policy.IsLive(table, FactsOf(table, row, columns)).IsLive;
                }
            }

            return asked.Where(id => _live[(table, id)] is not null).ToDictionary(id => id, id => _live[(table, id)]!.Value);
        }

        /// <summary>The rows, each of them: one that does not come back cannot be judged.</summary>
        private async Task<IReadOnlyList<Entity>> ReadAsync(string table, IReadOnlyCollection<Guid> ids, string[] columns, CancellationToken ct)
        {
            var query = new QueryExpression(table) { ColumnSet = new ColumnSet(columns) };
            query.Criteria.AddCondition(table + "id", ConditionOperator.In, ids.Cast<object>().ToArray());
            var rows = (await entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities;
            if (rows.Select(r => r.Id).Distinct().Count() != ids.Count)
            {
                throw new InvalidOperationException($"{ids.Count} rows of {table} were asked for and {rows.Count} came back; whether they are live is not known.");
            }

            return rows;
        }

        /// <summary>The codes of the rows the lookups name, only those.</summary>
        private async Task ReadCodesAsync(
            string table, IReadOnlyList<Entity> rows, IReadOnlyDictionary<string, TriggerPolicyColumnKind> columns, CancellationToken ct)
        {
            foreach (var column in columns.Where(c => c.Value == TriggerPolicyColumnKind.Code).Select(c => c.Key))
            {
                foreach (var target in rows.Select(r => r.GetAttributeValue<object>(column)).OfType<EntityReference>()
                    .GroupBy(r => r.LogicalName, StringComparer.Ordinal))
                {
                    if (!codeColumns.TryGetValue((table, column), out var codeColumn) || string.IsNullOrWhiteSpace(codeColumn))
                    {
                        throw new InvalidOperationException($"Which column of {target.Key} holds the code of {table}.{column} is not known.");
                    }

                    var missing = target.Select(r => r.Id).Distinct().Where(id => !_codes.ContainsKey((target.Key, codeColumn, id)));
                    foreach (var chunk in missing.Chunk(SignalEvaluator.PageSize))
                    {
                        foreach (var row in await ReadAsync(target.Key, chunk, [codeColumn], ct).ConfigureAwait(false))
                        {
                            _codes[(target.Key, codeColumn, row.Id)] = TextOf(row.GetAttributeValue<object>(codeColumn), target.Key, codeColumn);
                        }
                    }
                }
            }
        }

        private RowFacts FactsOf(string table, Entity row, IReadOnlyDictionary<string, TriggerPolicyColumnKind> columns)
        {
            string? status = null;
            var codes = new Dictionary<string, string?>(StringComparer.Ordinal);
            var dates = new Dictionary<string, DateOnly?>(StringComparer.Ordinal);
            foreach (var (column, kind) in columns)
            {
                var value = row.GetAttributeValue<object>(column);
                switch (kind)
                {
                    case TriggerPolicyColumnKind.Status:
                        status = TextOf(value, table, column);
                        break;
                    case TriggerPolicyColumnKind.Date:
                        dates[column] = value switch
                        {
                            null => null,
                            DateTime date => DateOnly.FromDateTime(date),
                            _ => throw NotReadable(table, column),
                        };
                        break;
                    default:
                        codes[column] = value is EntityReference target
                            ? _codes[(target.LogicalName, codeColumns[(table, column)], target.Id)]
                            : TextOf(value, table, column);
                        break;
                }
            }

            // A flagged row is no subject and no witness of the run, so none is judged here.
            return RowFacts.Create(table, policy.Columns, status, codes, dates, dontMonitor: false);
        }

        /// <summary>The value as the import compares it: a choice as its option number, a text trimmed, a blank as none.</summary>
        private static string? TextOf(object? value, string table, string column) => value switch
        {
            null => null,
            OptionSetValue option => option.Value.ToString(CultureInfo.InvariantCulture),
            string text => text.Trim() is { Length: > 0 } code ? code : null,
            _ => throw NotReadable(table, column),
        };

        private static InvalidOperationException NotReadable(string table, string column) =>
            new($"{table}.{column} holds a value of a type the trigger policy cannot be asked about.");
    }
}

/// <summary>How a call of <see cref="SignalBaseline"/> ended.</summary>
public enum SignalBaselineOutcome
{
    /// <summary>Every enabled policy is done.</summary>
    Completed,

    /// <summary>The cap was reached: call again with <see cref="SignalBaselineResult.Cursor"/>.</summary>
    More,

    /// <summary>A Signal evaluation holds the lease, or took it over: try again later.</summary>
    Busy,

    /// <summary>The batch is not one this pass may run for; nothing was evaluated.</summary>
    Refused,

    /// <summary>The pass stopped. What it wrote stands, and repeating the call goes on from there.</summary>
    Failed,
}

/// <summary>What one call of <see cref="SignalBaseline"/> did. The counts and the list are this call's own: a policy that is not done is in
/// neither <see cref="WillRaise"/> nor <see cref="PastDue"/> yet.</summary>
/// <param name="Reason">Why it was refused or failed: a constant of <see cref="SignalBaseline"/>.</param>
public sealed record SignalBaselineResult(SignalBaselineOutcome Outcome, string? Reason = null)
{
    /// <summary>The Signals written as Baselined.</summary>
    public int Baselined { get; init; }

    /// <summary>The live hits that raise a Signal once the rows count, at most: a suppression in force is not taken off.</summary>
    public int WillRaise { get; init; }

    /// <summary>Hits that are not live but that the writer refused to write a Signal for (no owner or core record, also when reading it failed).
    /// They are not baselined and raise as soon as it accepts them, so a caller repeats the pass, or shows them, before it goes on.</summary>
    public int Refused { get; init; }

    /// <summary>The Do items that were past due and are baselined, to be checked by a person.</summary>
    public IReadOnlyList<SignalBaselineItem> PastDue { get; init; } = Array.Empty<SignalBaselineItem>();

    /// <summary>Where the next call goes on; null when it is complete or was refused.</summary>
    public string? Cursor { get; init; }

    /// <summary>The policy the pass stopped at, when it did not complete.</summary>
    public string? PolicyCode { get; init; }
}

/// <summary>One subject of a policy, by id only.</summary>
public sealed record SignalBaselineItem(string PolicyCode, string Table, Guid Id);
