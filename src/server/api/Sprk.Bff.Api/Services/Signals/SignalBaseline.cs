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
/// subject alone. A row outside the scope is live. A Do item whose subject is not live is baselined: listed too when it was due before today
/// (UTC), left to raise when it is due today or later and the trigger policy says so.</para>
/// <para><b>Lease.</b> The nightly run holds no lease per policy, only the scheduler's lease of its job for the whole run. The pass takes that
/// same lease and renews it as the scheduler does (<see cref="ScheduledJobLeaseHold"/>), so the two never run together; a scheduled run that
/// falls due meanwhile is skipped by the scheduler. Event triggers and the re-evaluation after a publish take no lease: the key of a Signal's
/// episode decides between them and a pass.</para>
/// <para><b>The batch.</b> Nothing locks it. A call reads it again before each policy and before every
/// <see cref="SignalReevaluationJob.BaselineWritesPerCheck"/> writes, and stops when it is not as the call found it
/// (<see cref="BatchChanged"/>).</para>
/// <para><b>Codes.</b> A code on a lookup column compares with the text of the match column that the trigger policy names for it; a policy that
/// names none for a tested lookup is refused (<see cref="CodeColumnNotComparable"/>). A choice compares as its option number, a text trimmed.</para>
/// <para><b>Registration.</b> <c>MonitoringModule</c>, for its first caller, the Don't Monitor route.</para>
/// <para>§11: <i>Existing</i> - <see cref="SignalReevaluationJob"/> evaluates every policy, but with no batch or record of its own and it raises.
/// <i>Extension</i> - a scheduled job may not depend on the lease (Enforced by: <c>WorkloadPlacementGuardTests</c>), and which hits are live is a
/// question of the import, not of the rules. <i>Cost of doing nothing</i> - a release or a cleared flag floods the worklists.</para>
/// </remarks>
public sealed class SignalBaseline
{
    /// <summary>The batch does not exist.</summary>
    public const string BatchNotFound = "batch_not_found";

    /// <summary>The read did not return the record.</summary>
    public const string RecordNotReturned = "record_not_returned";

    /// <summary>The batch is not in Baselining.</summary>
    public const string BatchNotBaselining = "batch_not_baselining";

    /// <summary>The batch's status, policy hash or row version changed during the call. What was written before that stands
    /// (<see cref="SignalBaselineResult.Baselined"/>).</summary>
    public const string BatchChanged = "batch_changed";

    /// <summary>The policy, its hash as the caller has it and the hash stored on the batch are not all the same.</summary>
    public const string TriggerPolicyChanged = "trigger_policy_changed";

    /// <summary>A rule of the trigger policy tests a code on a lookup that the policy's <c>codeColumns</c> does not name, or on a column whose
    /// metadata does not say that it is a choice, a text or a lookup.</summary>
    public const string CodeColumnNotComparable = "code_column_not_comparable";

    /// <summary>The policy's <c>codeColumns</c> names a column that is no lookup to the stated table, or a match column that the table does not
    /// have as a text.</summary>
    public const string CodeColumnMismatch = "code_column_mismatch";

    /// <summary>A column that a live rule tests, or the match column of a reference table, is field-secured and not proven to be readable.</summary>
    public const string PolicyColumnNotProven = "policy_column_not_proven";

    /// <summary>A code of the policy on a lookup is not the code of exactly one active reference row, spelled as the policy has it.</summary>
    public const string CodeNotResolved = "code_not_resolved";

    /// <summary>The enabled policies could not be read to the end.</summary>
    public const string PoliciesIncomplete = "policies_incomplete";

    /// <summary>A policy could not be baselined; <see cref="SignalBaselineResult.PolicyCode"/> names it.</summary>
    public const string PolicyFailed = "policy_failed";

    /// <summary>The lease could not be asked for.</summary>
    public const string LeaseUnavailable = "lease_unavailable";

    /// <summary>The call ran longer than <see cref="MaxDuration"/>.</summary>
    public const string RanTooLong = "ran_too_long";

    /// <summary>How long the lease lives when its holder dies; renewed every third of it (the scheduler's own default).</summary>
    internal static readonly TimeSpan LeaseDuration = TimeSpan.FromMinutes(2);

    /// <summary>The longest a call may keep the nightly run from starting (the scheduler's own default for a run).</summary>
    internal static readonly TimeSpan MaxDuration = TimeSpan.FromHours(2);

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
    /// <param name="cap">The most Signals this call writes, from 1. Hits the writer refuses do not count toward it.</param>
    /// <exception cref="SignalEvaluationRefusedException">The run's reads are not proven; nothing was written.</exception>
    public Task<SignalBaselineResult> BaselineBatchAsync(
        ImportTriggerPolicy policy, string policyHash, Guid batchId, string? cursor, int cap, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentException.ThrowIfNullOrWhiteSpace(policyHash);
        ArgumentOutOfRangeException.ThrowIfLessThan(cap, 1);
        if (batchId == Guid.Empty) throw new ArgumentException("batchId must not be Guid.Empty.", nameof(batchId));

        return UnderLeaseAsync(cursor, async (hold, token) =>
        {
            var startedOn = _time.GetUtcNow().UtcDateTime;
            var batch = await _batches.ReadAsync(batchId, extraColumns: null, token).ConfigureAwait(false);
            var refusal = batch is null ? BatchNotFound
                : batch.Status != ImportBatchStatus.Baselining ? BatchNotBaselining
                : !IsHash(policy.Hash, policyHash) || !IsHash(batch.TriggerPolicyHash, policyHash) ? TriggerPolicyChanged
                : await CodesRefusalAsync(policy, token).ConfigureAwait(false);
            if (refusal is not null)
            {
                _logger.LogWarning("Baseline pass of import batch {ImportBatchId} was refused ({Reason}); nothing was evaluated.", batchId, refusal);
                return new SignalBaselineResult(SignalBaselineOutcome.Refused, refusal);
            }

            var run = await _evaluator.BeginRunAsync(token, alsoCounted: batchId).ConfigureAwait(false);
            var scope = new BatchScope(_entities, _batches, hold, policy, batch!, Today());
            var result = await PassAsync(run, scope, cursor, cap, token).ConfigureAwait(false) with { BatchVersion = batch!.RowVersion, StartedOn = startedOn };
            _logger.LogInformation(
                "Baseline pass of import batch {ImportBatchId}: {Outcome} {Reason} {PolicyCode}; baselined={Baselined} willRaise={WillRaise} " +
                "refused={Refused} pastDue={PastDue} liveButBaselined={LiveButBaselined} passedOver={PassedOver}.",
                batchId, result.Outcome, result.Reason, result.PolicyCode, result.Baselined, result.WillRaise, result.Refused, result.PastDue.Count,
                result.LiveButBaselined.Count, result.PassedOver.Count);
            return result;
        }, ct);
    }

    /// <summary>
    /// Baselines what would raise once the Don't Monitor flag of one record is cleared: the policies are evaluated as if that one record were
    /// not flagged, for the subjects that depend on it only. A record that is not flagged is left alone, and one that the read does not
    /// return is Failed (<see cref="RecordNotReturned"/>). The flag stays as it is: the caller clears it afterwards.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="table"/> has no Don't Monitor flag, or <paramref name="id"/> is empty.</exception>
    /// <exception cref="SignalEvaluationRefusedException">The run's reads are not proven; nothing was written.</exception>
    public Task<SignalBaselineResult> BaselineRecordAsync(string table, Guid id, CancellationToken ct = default)
    {
        if (!SignalEvaluator.HasFlag(table)) throw new ArgumentException($"'{table}' has no Don't Monitor flag.", nameof(table));
        if (id == Guid.Empty) throw new ArgumentException("id must not be Guid.Empty.", nameof(id));

        return UnderLeaseAsync(cursor: null, async (hold, token) =>
        {
            var record = (Table: table, Id: id);
            var run = await _evaluator.BeginRunAsync(token, despiteFlag: record).ConfigureAwait(false);
            var judged = await _evaluator.JudgeAsync(run, table, [id], dueColumn: null, token).ConfigureAwait(false);
            if (judged.Count == 0)
            {
                _logger.LogWarning("Baseline pass of {Table} {RecordId}: the read did not return the record; nothing was evaluated.", table, id);
                return new SignalBaselineResult(SignalBaselineOutcome.Failed, RecordNotReturned);
            }

            // Its conditions count already, so its new ones are real work and not a starting point.
            if (!judged.Any(row => row.Verdict == SignalGuardVerdict.Flagged))
            {
                return new SignalBaselineResult(SignalBaselineOutcome.Completed);
            }

            var result = await PassAsync(run, new RecordScope(_evaluator, hold, record, Today()), cursor: null, int.MaxValue, token).ConfigureAwait(false);
            _logger.LogInformation(
                "Baseline pass of {Table} {RecordId}: {Outcome} {Reason} {PolicyCode}; baselined={Baselined} standsBaselined={StandsBaselined} " +
                "willRaise={WillRaise} refused={Refused}.",
                table, id, result.Outcome, result.Reason, result.PolicyCode, result.Baselined, result.StandsBaselined, result.WillRaise, result.Refused);
            return result;
        }, ct);
    }

    private DateTime Today() => _time.GetUtcNow().UtcDateTime.Date;

    private static bool IsHash(string? stored, string asked) => string.Equals(stored?.Trim(), asked.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>Why the rows of a batch cannot be judged by <paramref name="policy"/>, or null. Asked in every call, before anything is evaluated:
    /// the metadata, the field security and the reference rows may have changed since the policy was approved. A column that no rule tests is
    /// not asked about.</summary>
    private async Task<string?> CodesRefusalAsync(ImportTriggerPolicy policy, CancellationToken ct)
    {
        var metadataOf = TriggerPolicyCodeColumns.MetadataOnce(table => _entities.GetColumnMetadataAsync(table, ct));
        if (await TriggerPolicyCodeColumns.CheckColumnsAsync(policy, metadataOf).ConfigureAwait(false) is { Count: > 0 } columns)
        {
            return Refused(columns, columns[0].Code == TriggerPolicyValidator.CodeColumnMismatchCode ? CodeColumnMismatch : CodeColumnNotComparable);
        }

        if (!await ColumnsAreReadableAsync(policy, metadataOf, ct).ConfigureAwait(false))
        {
            return PolicyColumnNotProven;
        }

        return await TriggerPolicyCodeColumns.CheckCodesAsync(_entities, policy, ct).ConfigureAwait(false) is { Count: > 0 } codes
            ? Refused(codes, CodeNotResolved)
            : null;

        string Refused(IReadOnlyList<TriggerPolicyError> errors, string reason)
        {
            _logger.LogWarning("Baseline pass: the trigger policy is not usable: {Errors}.",
                string.Join(", ", errors.Select(error => $"{error.Code} {error.Table}.{error.Column}").Distinct(StringComparer.Ordinal)));
            return reason;
        }
    }

    /// <summary>Whether this connection reads every column that a live rule tests and every match column. A field-secured one needs the proof;
    /// no answer about a column counts as secured.</summary>
    private async Task<bool> ColumnsAreReadableAsync(
        ImportTriggerPolicy policy, Func<string, Task<IReadOnlyDictionary<string, ColumnMetadata>>> metadataOf, CancellationToken ct)
    {
        var read = policy.Tables.SelectMany(table => policy.ColumnsTestedBy(table.Key, table.Value.LiveWhen).Keys.Select(column => (Table: table.Key, Column: column)))
            .Concat(policy.CodeColumns.Select(entry => (entry.Source.Table, entry.Source.Column)))
            .Distinct().GroupBy(column => column.Table, column => column.Column, StringComparer.Ordinal);
        foreach (var table in read)
        {
            var metadata = await metadataOf(table.Key).ConfigureAwait(false);
            var secured = table.Where(column => metadata.GetValueOrDefault(column)?.IsSecured != false).ToArray();
            if (secured.Length == 0) continue;
            string[] open;
            try
            {
                var proven = await ColumnReadProof.ProvenAsync(
                    new SdkColumnReadPermissionSource(_entities), table.Key, secured, orAdministrator: false, ct).ConfigureAwait(false);
                open = secured.Where(column => !proven.Contains(column)).ToArray();
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                _logger.LogWarning("Baseline pass: whether columns of {Table} can be read is not known ({ExceptionType}).", table.Key, ex.GetType().Name);
                return false;
            }

            if (open.Length > 0)
            {
                _logger.LogWarning("Baseline pass: no field security profile grants Read on {Columns} of {Table}.", string.Join(", ", open), table.Key);
                return false;
            }
        }

        return true;
    }

    /// <summary>The policies in the order of their codes, from <paramref name="cursor"/> on. It stops at the first that fails, so nobody confirms
    /// a count that leaves one out.</summary>
    private Task<SignalBaselineResult> PassAsync(SignalEvaluationRun run, Scope scope, string? cursor, int cap, CancellationToken ct) =>
        run.WriteAsync(async token =>
        {
            var enabled = await _job.ReadEnabledPoliciesAsync(token).ConfigureAwait(false);
            if (!enabled.IsComplete)
            {
                return new SignalBaselineResult(SignalBaselineOutcome.Failed, PoliciesIncomplete) { Cursor = cursor };
            }

            var total = new SignalBaselineResult(SignalBaselineOutcome.Completed);
            var pastDue = new List<SignalBaselineItem>();
            var passedOver = new List<string>();
            var liveButBaselined = new List<SignalBaselineItem>();
            foreach (var policy in enabled.Policies.Where(p => cursor is null || StringComparer.OrdinalIgnoreCase.Compare(p.Code, cursor) >= 0))
            {
                scope.PastDue.Clear();
                var part = await _job.BaselinePolicyAsync(policy, run, scope, cap - total.Baselined, token).ConfigureAwait(false);
                // What is written is not met again; everything else of a policy that is not done is, so it is counted when it is done.
                total = total with { Baselined = total.Baselined + part.Baselined, PastDue = pastDue, PassedOver = passedOver, LiveButBaselined = liveButBaselined };
                var goOnHere = total with { Cursor = policy.Code };
                if (scope.IsLeaseLost)
                {
                    return Stopped(scope.Hold, goOnHere with { PolicyCode = policy.Code });
                }

                switch (part.State)
                {
                    case PolicyBaselineState.Failed:
                        return goOnHere with { Outcome = SignalBaselineOutcome.Failed, Reason = PolicyFailed, PolicyCode = policy.Code };
                    case PolicyBaselineState.MayNotWrite:
                        return goOnHere with { Outcome = SignalBaselineOutcome.Refused, Reason = BatchChanged, PolicyCode = policy.Code };
                    case PolicyBaselineState.More:
                        return goOnHere with { Outcome = SignalBaselineOutcome.More };
                    case PolicyBaselineState.NotEvaluated:
                        passedOver.Add(policy.Code);
                        break;
                    case PolicyBaselineState.Done:
                        total = total with
                        {
                            WillRaise = total.WillRaise + part.WillRaise,
                            Refused = total.Refused + part.Refused,
                            StandsBaselined = total.StandsBaselined + part.BaselinedSubjects.Count,
                        };
                        pastDue.AddRange(scope.PastDue.Where(row => part.BaselinedSubjects.Contains(row.Id))
                            .Select(row => new SignalBaselineItem(policy.Code, row.Table, row.Id)));
                        liveButBaselined.AddRange(part.LiveButBaselined.Select(hit => new SignalBaselineItem(policy.Code, hit.SubjectEntity, hit.SubjectId)));
                        break;
                }
            }

            return total;
        }, ct);

    /// <summary>How a call ends whose hold cancelled it: another evaluation has the lease, or may have it, or the call ran too long.</summary>
    private static SignalBaselineResult Stopped(ScheduledJobLeaseHold hold, SignalBaselineResult soFar) => hold.RanTooLong
        ? soFar with { Outcome = SignalBaselineOutcome.Failed, Reason = RanTooLong }
        : soFar with { Outcome = SignalBaselineOutcome.Busy };

    /// <param name="cursor">Where the call was to start, returned when it ends before its first policy.</param>
    /// <param name="pass">The work; its token is cancelled when the lease is lost.</param>
    private async Task<SignalBaselineResult> UnderLeaseAsync(
        string? cursor, Func<ScheduledJobLeaseHold, CancellationToken, Task<SignalBaselineResult>> pass, CancellationToken ct)
    {
        ScheduledJobLeaseGrant grant;
        try
        {
            grant = await _lease.TryAcquireAsync(SignalReevaluationJob.JobIdConstant, occurrenceUtc: null, LeaseDuration, ct).ConfigureAwait(false);
        }
        catch (ScheduledJobLeaseUnavailableException ex)
        {
            _logger.LogError(ex, "Baseline pass: the lease of the Signal evaluation could not be asked for; nothing was evaluated.");
            return new SignalBaselineResult(SignalBaselineOutcome.Failed, LeaseUnavailable) { Cursor = cursor };
        }

        var busy = new SignalBaselineResult(SignalBaselineOutcome.Busy) { Cursor = cursor };
        if (grant is not { Status: ScheduledJobLeaseStatus.Granted, Token: { } token })
        {
            return busy;
        }

        await using var hold = new ScheduledJobLeaseHold(
            _lease, SignalReevaluationJob.JobIdConstant, token, LeaseDuration, MaxDuration, _time, _logger);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct, hold.LostToken);
        try
        {
            return await pass(hold, stop.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (hold.IsLost && !ct.IsCancellationRequested && ex is not SignalEvaluationRefusedException)
        {
            return Stopped(hold, busy); // before its first policy: PassAsync answers for the rest
        }
    }

    private abstract class Scope(ScheduledJobLeaseHold hold, DateTime today) : ISignalBaselineScope
    {
        /// <summary>The Do items of the policy asked about last that are not live and were due before today.</summary>
        public HashSet<(string Table, Guid Id)> PastDue { get; } = new();

        public ScheduledJobLeaseHold Hold => hold;

        public bool IsLeaseLost => hold.IsLost;

        public abstract Task<IReadOnlyList<Guid>?> SubjectsAsync(SignalEvaluationPolicy policy, CancellationToken ct);

        public abstract Task<bool> MayWriteAsync(CancellationToken ct);

        public async Task<IReadOnlyList<SignalHit>> OfScopeAsync(IReadOnlyList<SignalHit> hits, CancellationToken ct)
        {
            var own = new HashSet<(string, Guid)>();
            foreach (var table in hits.SelectMany(h => h.Witnesses.Select(w => (w.Table, w.Id)).Append((Table: h.SubjectEntity, Id: h.SubjectId)))
                .GroupBy(row => row.Table, row => row.Id, StringComparer.Ordinal))
            {
                own.UnionWith((await RowsOfScopeAsync(table.Key, table, ct).ConfigureAwait(false)).Keys.Select(id => (table.Key, id)));
            }

            return hits.Where(h => own.Contains((h.SubjectEntity, h.SubjectId)) || h.Witnesses.Any(w => own.Contains((w.Table, w.Id)))).ToList();
        }

        public async Task<IReadOnlySet<Guid>> NotLiveAsync(SignalEvaluationPolicy policy, IReadOnlyList<SignalHit> hits, CancellationToken ct)
        {
            var isDoLane = policy.Lane == SignalWriter.LaneDo;
            var notLive = new HashSet<Guid>();
            var undecided = new List<SignalHit>();
            foreach (var table in hits.GroupBy(h => h.SubjectEntity, StringComparer.Ordinal))
            {
                var own = await RowsOfScopeAsync(table.Key, table.Select(h => h.SubjectId), ct).ConfigureAwait(false);
                foreach (var hit in table)
                {
                    if (own.TryGetValue(hit.SubjectId, out var isLive) && !isLive)
                    {
                        if (isDoLane && hit.DueDate is { } due)
                        {
                            if (due < today) PastDue.Add((hit.SubjectEntity, hit.SubjectId));
                            else if (OpenFutureDoItemsAreLive(hit.SubjectEntity)) continue;
                        }

                        notLive.Add(hit.SubjectId);
                    }
                    else if (!isDoLane && hit.Witnesses.Any(w => w.Date is not null))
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

    /// <summary>One flagged record: it is not live, wherever it counts. It reads no column of a live rule, so it needs no proof that one can be
    /// read.</summary>
    private sealed class RecordScope(SignalEvaluator evaluator, ScheduledJobLeaseHold hold, (string Table, Guid Id) record, DateTime today) : Scope(hold, today)
    {
        public override async Task<IReadOnlyList<Guid>?> SubjectsAsync(SignalEvaluationPolicy policy, CancellationToken ct) =>
            await evaluator.SubjectsDependingOnAsync(policy, record, ct).ConfigureAwait(false);

        /// <summary>A record alone has no state that could change what the pass is about.</summary>
        public override Task<bool> MayWriteAsync(CancellationToken ct) => Task.FromResult(true);

        protected override Task<IReadOnlyDictionary<Guid, bool>> RowsOfScopeAsync(string table, IEnumerable<Guid> ids, CancellationToken ct) =>
            Task.FromResult<IReadOnlyDictionary<Guid, bool>>(
                ids.Distinct().Where(id => table == record.Table && id == record.Id).ToDictionary(id => id, _ => false));

        /// <summary>The default of a trigger policy, which a record alone does not have (<see cref="ImportTriggerPolicy.OpenFutureDoLaneLive"/>).</summary>
        protected override bool OpenFutureDoItemsAreLive(string table) => true;
    }

    /// <summary>The rows of one batch, judged by its trigger policy.</summary>
    private sealed class BatchScope(
        IGenericEntityService entities, ImportBatchStore batches, ScheduledJobLeaseHold hold, ImportTriggerPolicy policy, ImportBatchSnapshot batch,
        DateTime today) : Scope(hold, today)
    {
        // A row's answer does not change within a pass.
        private readonly Dictionary<(string Table, Guid Id), bool?> _live = new();
        private readonly ReferenceTexts _texts = new();

        public override Task<IReadOnlyList<Guid>?> SubjectsAsync(SignalEvaluationPolicy signalPolicy, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<Guid>?>(null);

        public override async Task<bool> MayWriteAsync(CancellationToken ct) =>
            await batches.ReadAsync(batch.Id, extraColumns: null, ct).ConfigureAwait(false) is { } now
            && now.Status == batch.Status && now.TriggerPolicyHash == batch.TriggerPolicyHash && now.RowVersion == batch.RowVersion;

        protected override bool OpenFutureDoItemsAreLive(string table) => policy.OpenFutureDoLaneLive(table);

        protected override async Task<IReadOnlyDictionary<Guid, bool>> RowsOfScopeAsync(string table, IEnumerable<Guid> ids, CancellationToken ct)
        {
            var asked = ids.Distinct().ToList();
            if (!MigrationGuard.LandingTables.Contains(table))
            {
                return new Dictionary<Guid, bool>(); // an import writes no row of it
            }

            // Only what a live rule tests. Without one nothing is tested, and the policy's default answers.
            var columns = policy.Tables.TryGetValue(table, out var rules)
                ? policy.ColumnsTestedBy(table, rules.LiveWhen)
                : new Dictionary<string, TriggerPolicyColumnKind>();
            foreach (var chunk in asked.Where(id => !_live.ContainsKey((table, id))).Chunk(SignalEvaluator.PageSize))
            {
                var rows = await ReadAsync(table, chunk, [LandingColumns.ImportBatch, .. columns.Keys], ct).ConfigureAwait(false);
                foreach (var column in columns.Keys)
                {
                    if (policy.CodeColumnOf(table, column) is { } source)
                    {
                        var named = rows.Where(IsOfBatch).Select(row => row.GetAttributeValue<object?>(column)).OfType<EntityReference>();
                        await _texts.ReadAsync(entities, source, named.Select(reference => reference.Id), ct).ConfigureAwait(false);
                    }
                }

                foreach (var row in rows)
                {
                    _live[(table, row.Id)] = IsOfBatch(row)
                        ? policy.IsLive(table, FactsOf(table, row, columns)).IsLive
                        : null;
                }
            }

            return asked.Where(id => _live[(table, id)] is not null).ToDictionary(id => id, id => _live[(table, id)]!.Value);
        }

        private bool IsOfBatch(Entity row) => row.GetAttributeValue<EntityReference>(LandingColumns.ImportBatch)?.Id == batch.Id;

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

        /// <summary>The facts of a stored row, made as the import makes them. A flagged row is no subject and no witness of the run, so none is
        /// judged here.</summary>
        private RowFacts FactsOf(string table, Entity row, IReadOnlyDictionary<string, TriggerPolicyColumnKind> columns) =>
            RowFacts.FromValues(policy, table, columns, row.GetAttributeValue<object?>, _texts, column => NotReadable(table, column));

        private static InvalidOperationException NotReadable(string table, string column) =>
            new($"{table}.{column} holds a value the trigger policy cannot be asked about.");
    }
}

/// <summary>How a call of <see cref="SignalBaseline"/> ended.</summary>
public enum SignalBaselineOutcome
{
    /// <summary>Every enabled policy is done.</summary>
    Completed,

    /// <summary>The cap was reached: call again with <see cref="SignalBaselineResult.Cursor"/>.</summary>
    More,

    /// <summary>A Signal evaluation holds the lease, or the pass could not keep it: try again later.</summary>
    Busy,

    /// <summary>The batch is not one this pass may run for, and nothing was evaluated; or it changed during the call
    /// (<see cref="SignalBaseline.BatchChanged"/>), and what was written before that stands.</summary>
    Refused,

    /// <summary>The pass stopped. What it wrote stands, and repeating the call goes on from there.</summary>
    Failed,
}

/// <summary>What one call of <see cref="SignalBaseline"/> did. The counts and the lists are this call's own, so those of the calls of one pass add
/// up: a policy that is not done is in <see cref="Baselined"/> only.</summary>
/// <param name="Reason">Why it was refused or failed: a constant of <see cref="SignalBaseline"/>.</param>
public sealed record SignalBaselineResult(SignalBaselineOutcome Outcome, string? Reason = null)
{
    /// <summary>The Signals written as Baselined.</summary>
    public int Baselined { get; init; }

    /// <summary>The hits that are not live and whose latest Signal stands as Baselined at the end of the call: those in <see cref="Baselined"/> and
    /// those of an earlier call, also one for a batch. A hit with evidence dated after the pass can be in this number and in
    /// <see cref="WillRaise"/>.</summary>
    public int StandsBaselined { get; init; }

    /// <summary>At most how many of the hits raise a Signal once the rows count: the live ones, also while a mute or a quiet window holds them back
    /// or when their core record is refused, and those that are not live but whose evidence is dated after the pass, or whose open Signal is of
    /// another core record. A hit whose open Signal is of another version of the policy counts too, live or not: the next run replaces it. The
    /// hits in <see cref="Refused"/> come on top; one that is not live, refused, and has evidence after the pass is in both.</summary>
    public int WillRaise { get; init; }

    /// <summary>Hits that are not live but that the writer refused to write a Signal for (no owner or core record, or a rule text that cannot be
    /// filled in). They are not baselined and raise as soon as it accepts them, so a caller repeats the pass, or shows them, before it goes
    /// on. A read that fails is no refusal: it ends the pass as <see cref="SignalBaselineOutcome.Failed"/>.</summary>
    public int Refused { get; init; }

    /// <summary>The Do items that were past due, whose subject is not live and whose latest Signal is Baselined, to be checked by a
    /// person.</summary>
    public IReadOnlyList<SignalBaselineItem> PastDue { get; init; } = Array.Empty<SignalBaselineItem>();

    /// <summary>The hits of a batch's rows (the subject, or a row of its evidence) that are live but whose latest Signal stands as Baselined, so that
    /// nothing raises them now. The pass neither closes nor changes them. They are not in <see cref="StandsBaselined"/>.</summary>
    public IReadOnlyList<SignalBaselineItem> LiveButBaselined { get; init; } = Array.Empty<SignalBaselineItem>();

    /// <summary>The row version of the batch that the call ran for; null for a record, and when the call ended before its first policy.</summary>
    public string? BatchVersion { get; init; }

    /// <summary>When the call began, UTC; null as <see cref="BatchVersion"/> is.</summary>
    public DateTime? StartedOn { get; init; }

    /// <summary>The codes of the enabled policies that no pass evaluates in this environment: their scope, or a table or column that it does not
    /// have. They raise nothing.</summary>
    public IReadOnlyList<string> PassedOver { get; init; } = Array.Empty<string>();

    /// <summary>Where the next call goes on; null when it is complete, or was refused before its first policy. A call that ended before its first policy returns the
    /// cursor it was given, so it is null too when that call was to start from the beginning.</summary>
    public string? Cursor { get; init; }

    /// <summary>The policy the pass stopped at, when it did not complete.</summary>
    public string? PolicyCode { get; init; }
}

/// <summary>One subject of a policy, by id only.</summary>
public sealed record SignalBaselineItem(string PolicyCode, string Table, Guid Id);
