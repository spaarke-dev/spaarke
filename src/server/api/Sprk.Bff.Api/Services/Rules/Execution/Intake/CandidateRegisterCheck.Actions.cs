using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;

namespace Sprk.Bff.Api.Services.Rules.Execution.Intake;

/// <summary>
/// Whether the Action of each confirmed candidate still is what was confirmed (spaarke-rules-engine-r1 task 500b). No Tasks are made from one that is not, so a person
/// has to learn of it: it becomes a case (<see cref="CandidateCaseKind.ActionNotAsConfirmed"/>), and the confirmer and the reviewer are told.
/// </summary>
/// <remarks>
/// <para><b>First news and safety net.</b> An evaluation that refuses such an Action records it itself (<c>EvaluateActionJobHandler.CandidateAction.cs</c>); the next run
/// here tells the people. Every other finished candidate has its turn a day after its entry was last written, the longest waiting first: that finds an Action that
/// was changed after its Tasks were made.</para>
/// <para><b>What ends a case.</b> The Action is as confirmed again (<see cref="RunCandidate.ActionRestored"/> counts it, so a later difference is told anew), or it is
/// gone. A deleted Action is neither a case nor a notice here.</para>
/// <para><b>Which row.</b> The Action the candidate names; while it cannot be read or names none, whichever of the ids a candidate's Action can have
/// (<see cref="CandidateActionRecorder.ActionIdsOf"/>).</para>
/// <para><b>Not known.</b> A read that faults, or a row that a query does not find and a read by id does not call missing, changes nothing and ends nothing.</para>
/// <para><b>The run's report</b> is one log line: how many were compared, how many differ, and how long ago the oldest of them was compared before. Finished candidates
/// only become more; when that age grows, <see cref="EntriesPerRun"/> is too small.</para>
/// </remarks>
internal sealed partial class CandidateRegisterCheck
{
    /// <summary>How long after its last write the entry of a finished candidate is due.</summary>
    internal static readonly TimeSpan ActionCheckedEvery = TimeSpan.FromHours(24);

    /// <summary>How many ids one query of the Actions names.</summary>
    private const int ActionIdsPerQuery = 500;

    /// <summary>One pass over the Actions. False when an entry could not be written or a fault kept somebody from being told; what was not known has its next turn.</summary>
    private async Task<bool> CheckActionsAsync(CancellationToken ct)
    {
        var now = _time.GetUtcNow();
        var (changed, due) = await _register.ActionsToCheckAsync(EntriesRead, EntriesPerRun / 2, (now - ActionCheckedEvery).UtcDateTime, ct).ConfigureAwait(false);
        var app = await _dataverse.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        var (compared, differ, unknown, faulted, notTold) = (0, 0, 0, 0, 0);
        TimeSpan? oldest = null;
        foreach (var group in new[] { changed, due })
        {
            var candidates = await _store.LookAsync([.. group.Select(e => e.Candidate.CandidateId)], ct).ConfigureAwait(false);
            var ids = group.ToDictionary(e => e.Candidate.CandidateId, e => ActionIdsOf(e.Candidate.CandidateId, candidates));
            var actions = await ActionsOfAsync(ids, ct).ConfigureAwait(false);
            var done = 0;
            foreach (var entry in group)
            {
                if (done == EntriesPerRun)
                    break;
                var age = now - LastCompared(entry);
                oldest = oldest > age ? oldest : age;
                var look = await LookAtActionAsync(entry, ids[entry.Candidate.CandidateId], actions, candidates, app, ct).ConfigureAwait(false);
                var next = look.Known ? Noted(entry.Candidate, look.Difference, look.IsThere, now) : entry.Candidate;
                var written = await WriteAsync(entry, next, entry.IsOpen, ct).ConfigureAwait(false);
                done += written is null ? 0 : 1;
                faulted += written is null ? 1 : 0;
                unknown += look.Known ? 0 : 1;
                differ += next.ActionMismatch is null ? 0 : 1;
                if (written == true && look is { Known: true, Difference: { } reason, Confirmed: { } confirmed })
                    notTold += (await _notifier.TellActionChangedAsync(confirmed, entry.RightId, reason, next.ActionRestored, ct).ConfigureAwait(false)).Faults == 0 ? 0 : 1;
            }

            compared += done;
        }

        _logger.LogInformation(
            "[RULES-INTAKE] check of confirmed Actions: {Compared} compared, {Differ} not as confirmed, {Unknown} not known this time, {Faulted} not written, {NotTold} notices to try again; the oldest was compared {OldestHours} hours ago.",
            compared, differ, unknown, faulted, notTold, (int)(oldest?.TotalHours ?? 0));
        return faulted + notTold == 0;
    }

    /// <summary>When the entry's Action was last compared; when it never was, when the entry was opened.</summary>
    private DateTimeOffset LastCompared(CandidateEntry entry) =>
        (entry.Candidate.ActionCheckedAt ?? entry.State.EvaluatedAt) is { } at && NodaTime.Text.InstantPattern.ExtendedIso.Parse(at) is { Success: true, Value: var then }
            ? then.ToDateTimeOffset()
            : _time.GetUtcNow();

    private static RunCandidate Noted(RunCandidate entry, string? difference, bool isThere, DateTimeOffset now) => entry with
    {
        ActionMismatch = difference,
        ActionRestored = entry.ActionRestored + (entry.ActionMismatch is not null && difference is null && isThere ? 1 : 0),
        ActionCheckedAt = RulesRunState.FormatInstant(NodaTime.Instant.FromDateTimeOffset(now)),
    };

    /// <summary>What one look at an Action gave. Known: it could be told. IsThere: the Action exists. Difference: the reason, when it is not as confirmed. Confirmed:
    /// the candidate, when it can be read: who is told.</summary>
    private readonly record struct ActionLook(bool Known, bool IsThere = false, string? Difference = null, DocketCandidate? Confirmed = null);

    private async Task<ActionLook> LookAtActionAsync(
        CandidateEntry entry, IReadOnlyList<Guid> ids, IReadOnlyDictionary<Guid, Entity> actions, IReadOnlyDictionary<Guid, CandidateRowVerdict> candidates, Guid app,
        CancellationToken ct)
    {
        var id = entry.Candidate.CandidateId;
        try
        {
            if (app == Guid.Empty)
                return new ActionLook(Known: false);

            // Only a case can end here, so only then the reads by id are needed.
            if (!actions.TryGetValue(id, out var action))
                return new ActionLook(entry.Candidate.ActionMismatch is null || await AreGoneAsync(ids, ct).ConfigureAwait(false));

            var found = candidates.TryGetValue(id, out var row);
            if (!found && !await IsGoneAsync(id, ct).ConfigureAwait(false))
                return new ActionLook(Known: false);

            var reading = found ? CandidateActionCheck.ReadingOf(row) : new CandidateReading(null);
            var answer = await CandidateActionCheck.CompareRowAsync((_, _, _) => Task.FromResult(reading), id, action, app, ct).ConfigureAwait(false);
            return answer.Verdict switch
            {
                CandidateActionVerdict.Equal => new ActionLook(true, true),
                CandidateActionVerdict.Moved => new ActionLook(true, true, EvaluateActionJobHandler.CandidateMovedReason, reading.Confirmed),
                CandidateActionVerdict.NotAsConfirmed => new ActionLook(true, true, EvaluateActionJobHandler.CandidateNotAsConfirmedReason, reading.Confirmed),
                _ => new ActionLook(Known: false),
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-INTAKE] candidate {CandidateId}: its Action could not be compared ({ExceptionType}).", id, ex.GetType().Name);
            return new ActionLook(Known: false);
        }
    }

    private async Task<bool> AreGoneAsync(IReadOnlyList<Guid> ids, CancellationToken ct)
    {
        foreach (var id in ids)
        {
            if (!await IsGoneAsync(id, ct).ConfigureAwait(false))
                return false;
        }

        return true;
    }

    /// <summary>The ids the Action of <paramref name="candidateId"/> is looked for at: the one its row names, when that is one an Action of it can have; otherwise all.</summary>
    private static IReadOnlyList<Guid> ActionIdsOf(Guid candidateId, IReadOnlyDictionary<Guid, CandidateRowVerdict> candidates)
    {
        var all = CandidateActionRecorder.ActionIdsOf(candidateId);
        return candidates.TryGetValue(candidateId, out var row) && row.Row?.Candidate.ActionEventId is { } named && all.Contains(named) ? [named] : all;
    }

    /// <summary>
    /// The Actions at <paramref name="ids"/>, by candidate, read as the application; of several the one that holds the claim. A candidate that is not in the answer has none
    /// that this read found.
    /// </summary>
    private async Task<IReadOnlyDictionary<Guid, Entity>> ActionsOfAsync(IReadOnlyDictionary<Guid, IReadOnlyList<Guid>> ids, CancellationToken ct)
    {
        var found = new Dictionary<Guid, Entity>();
        foreach (var some in ids.Values.SelectMany(i => i).Chunk(ActionIdsPerQuery))
        {
            var query = new QueryExpression(EngineEventColumns.Table) { ColumnSet = new ColumnSet(CandidateActionCheck.ActionColumns), TopCount = some.Length };
            query.Criteria.AddCondition(EngineEventColumns.Table + "id", ConditionOperator.In, some.Select(id => (object)id).ToArray());
            foreach (var row in (await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities)
                found[row.Id] = row;
        }

        var actions = new Dictionary<Guid, Entity>();
        foreach (var (candidateId, own) in ids)
        {
            if (own.Where(found.ContainsKey).Select(id => found[id])
                    .MaxBy(row => row.GetAttributeValue<string>(EngineEventColumns.IntentKey) == CandidateActionRecorder.ClaimOf(candidateId)) is { } action)
                actions[candidateId] = action;
        }

        return actions;
    }
}
