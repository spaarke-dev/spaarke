using System.Data;
using System.Globalization;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Notifications;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;

namespace Sprk.Bff.Api.Services.Rules.Evaluation;

/// <summary>
/// What the register keeps of one docket candidate (spaarke-rules-engine-r1 task 500b): ids, codes and states. Never a text, a number or a date of the right.
/// </summary>
public sealed record RunCandidate
{
    /// <summary>The candidate, which is also the id of its <c>sprk_event</c> row.</summary>
    public Guid CandidateId { get; init; }

    /// <summary>Whether the candidate's row is known to have been created.</summary>
    public bool Stored { get; init; }

    /// <summary>When the entry was last looked at by the register check, ISO 8601 UTC.</summary>
    public string? CheckedAt { get; init; }

    /// <summary>The row was deleted before the candidate was decided.</summary>
    public bool Deleted { get; init; }

    /// <summary>Why the row cannot be used (a reason of <c>CandidateRow</c>); null when it can.</summary>
    public string? RefusedReason { get; init; }

    /// <summary>
    /// The candidate's stored reviewer when its row was last met: who is told when the row is deleted before the candidate is decided. Null when there is none, and
    /// once the candidate is finished.
    /// </summary>
    public Guid? Reviewer { get; init; }

    /// <summary>The stored reviewer who cannot read the right; null when there is none.</summary>
    public Guid? RefusedReviewer { get; init; }

    /// <summary>An office event joined the candidate after it was decided, and nobody could be told.</summary>
    public bool EventNotTold { get; init; }

    /// <summary>
    /// Why the Action of the confirmed candidate is not what was confirmed (<c>moved</c>, <c>not_as_confirmed</c>); null while it is, while nobody has seen a
    /// difference, and when the Action is gone.
    /// </summary>
    public string? ActionMismatch { get; init; }

    /// <summary>How often the Action was as confirmed again after a difference: a new difference is then told anew.</summary>
    public int ActionRestored { get; init; }

    /// <summary>
    /// Why the Tasks a person left out with the confirmation were created all the same, or others than those were left out (a <see cref="TaskChoiceNotUsed"/>; task 408b-2); null when
    /// that did not happen.
    /// </summary>
    public string? ChoiceNotUsed { get; init; }

    /// <summary>When the Action was last compared with the candidate, ISO 8601 UTC. Not set by a look that could not tell.</summary>
    public string? ActionCheckedAt { get; init; }
}

/// <summary>Why what a person left out with a confirmation or a close was not used as it was: the stable words of <see cref="RunCandidate.ChoiceNotUsed"/> and <see cref="RunCloseChoice.Ended"/>.</summary>
internal static class TaskChoiceNotUsed
{
    /// <summary>What was stored is not as this application wrote it, or not of this confirmation: every Task is created.</summary>
    internal const string NotTrusted = "not_trusted";

    /// <summary>The Action has a choice of an earlier confirmation, which stands.</summary>
    internal const string OtherChoice = "other_choice";

    /// <summary>The Action of the close is recorded and somebody changed it before its evaluation was submitted, so nothing more is done with it here.</summary>
    internal const string AlreadyRecorded = "already_recorded";

    /// <summary>The close was ended before because the Task was open or had another close, and has it again: every Task is created.</summary>
    internal const string ClosedAgain = "closed_again";
}

/// <summary>A trusted register entry as it was read: what it holds, and the row version its next write is conditional on.</summary>
internal sealed record CandidateEntry(RulesRunState State, string RowVersion)
{
    public RunCandidate Candidate => State.Candidate!;

    public Guid RightId => State.RightId;

    /// <summary>Whether the candidate is not known to be finished.</summary>
    public bool IsOpen => State.Status == RulesRunStatus.InProgress;

    /// <summary>Whether the entry was opened before <paramref name="time"/>.</summary>
    public bool OpenedBefore(DateTimeOffset time) => IsBefore(State.EvaluatedAt, time);

    /// <summary>Whether the Action was last compared before <paramref name="time"/>; when it never was, whether the entry was opened before it.</summary>
    public bool ActionComparedBefore(DateTimeOffset time) => IsBefore(Candidate.ActionCheckedAt ?? State.EvaluatedAt, time);

    private static bool IsBefore(string? instant, DateTimeOffset time) =>
        instant is { } at && NodaTime.Text.InstantPattern.ExtendedIso.Parse(at) is { Success: true, Value: var then } && then.ToDateTimeOffset() < time;
}

/// <summary>
/// The register of docket candidates (spaarke-rules-engine-r1 task 500b): THAT a candidate exists and is not decided yet, recorded beside its own row, so that a
/// row that is deleted is noticed. One <c>sprk_processingjob</c> row of the rules run kind per candidate.
/// </summary>
/// <remarks>
/// <para>§11: <i>Existing</i> - this recorder's closure record: the same table, integrity proof and one-transaction completion. <i>Extension</i> - one more optional
/// member of <see cref="RulesRunState"/>; the closure record itself is found by a source Action, which a candidate does not have. <i>Cost of doing nothing</i> - a
/// candidate whose row is deleted leaves no trace, and nobody learns that an office event was never decided.</para>
/// <para><b>Key.</b> The candidate alone (<see cref="CandidateRunIdFor"/>). The source Action is <see cref="Guid.Empty"/>, so <see cref="FindRunsOfActionAsync"/>
/// and every reader of an Action's run never meets an entry.</para>
/// <para><b>Trust.</b> An entry is used only when this application alone created and last modified it.</para>
/// <para><b>Order, and what a crash between two writes leaves.</b>
/// (1) Entry opened, row not created: an entry that is not "stored". It is counted in a log line, never reported, and closed by the register check when no create can be under way any more.
/// (2) Row created, entry not marked stored: the register check marks it when it meets the row. A create that is repeated finds the row by its key.
/// (3) The finished write and the entry's completion are one transaction, so neither is without the other. When the entry cannot take part, the candidate is
/// written alone and the register check closes the entry when it meets the finished row.
/// (4) Everything the register check finds is one conditional write per entry: a crash before it leaves the entry as it was, and the next run finds it again.</para>
/// </remarks>
public partial class RunRecorder
{
    /// <summary>The name prefix of a register entry; the candidate id follows.</summary>
    internal const string CandidateNamePrefix = "Rules candidate ";

    /// <summary>The most entries with a case that are read for one answer.</summary>
    internal const int MaxCandidateCases = 5_000;

    /// <summary>There is no Secure Record owner team. Nothing was written.</summary>
    internal const string OwnerTeamNotFoundCode = "rules.candidate.owner_team_not_found";

    /// <summary>There is more than one Secure Record owner team, or business unit. Nothing was written.</summary>
    internal const string OwnerTeamAmbiguousCode = "rules.candidate.owner_team_ambiguous";

    private const string RunIdColumn = RunEntity + "id";
    private const int CandidatePageSize = 250;

    /// <summary>The id of <paramref name="candidateId"/>'s entry.</summary>
    internal static Guid CandidateRunIdFor(Guid candidateId) => RunIdFor(Guid.Empty, Guid.Empty, CandidatePassKey(candidateId));

    private static string CandidatePassKey(Guid candidateId) => $"candidate|{candidateId:N}";

    /// <summary>
    /// Opens the entry of a candidate that is about to be created: the only create of a register row. A row that is already at the entry's id is used when it is this
    /// candidate's own open entry, written by this application alone. A fault is thrown: then there is no candidate.
    /// </summary>
    /// <exception cref="RulesRunOwnerRefusedException">The Secure Record owner team is not exactly one; nothing was written.</exception>
    /// <exception cref="RulesRunRefusedException">Another row is at the entry's id; it is left as it is.</exception>
    internal virtual async Task OpenCandidateAsync(
        Guid candidateId, Guid rightId, IConfiguration configuration, CancellationToken ct)
    {
        if (candidateId == Guid.Empty || rightId == Guid.Empty)
            throw new ArgumentException("An entry names its candidate and its right.");

        var runId = CandidateRunIdFor(candidateId);
        var seed = new RulesRunState
        {
            RunId = runId,
            RightId = rightId,
            PassKey = CandidatePassKey(candidateId),
            EvaluatedAt = RulesRunState.FormatInstant(NodaTime.Instant.FromDateTimeOffset(_time.GetUtcNow())),
            Candidate = new RunCandidate { CandidateId = candidateId },
        };
        try
        {
            await OpenSecureTeamRowAsync(seed, $"{CandidateNamePrefix}{candidateId:N}", candidateId.ToString("N"), ProcessingJobType.RulesEvaluation, configuration, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (OutboxService.IsDuplicateRow(ex))
        {
            if (!await IsOpenEntryOfAsync(runId, candidateId, rightId, ProcessingJobType.RulesEvaluation, ct).ConfigureAwait(false))
                throw;
        }
    }

    /// <summary>
    /// Creates a row of this recorder that the Secure Record owner team owns, alone and before what it is about: the one method that does, for the register and for the tries of a close (task 405as).
    /// A seed with an end (<see cref="RulesRunStatus.Completed"/>) is stored as an ended row, any other one as an open row. A row that is already at the id is the caller's to judge.
    /// </summary>
    /// <exception cref="RulesRunOwnerRefusedException">The Secure Record owner team is not exactly one; nothing was written.</exception>
    private async Task OpenSecureTeamRowAsync(
        RulesRunState seed, string name, string correlationId, ProcessingJobType jobType, IConfiguration configuration, CancellationToken ct)
    {
        var (teamId, refusal) = await SecureChildShareSynchronizer.ResolveSecureOwnerTeamAsync(_entities, configuration, ct).ConfigureAwait(false);
        if (refusal is not null)
            throw new RulesRunOwnerRefusedException(seed.RunId, OwnerTeamAmbiguousCode);
        if (teamId is not { } ownerTeamId || ownerTeamId == Guid.Empty)
            throw new RulesRunOwnerRefusedException(seed.RunId, OwnerTeamNotFoundCode);

        var ended = seed.Status == RulesRunStatus.Completed;
        var row = new Entity(RunEntity, seed.RunId)
        {
            [JobTypeColumn] = new OptionSetValue((int)jobType),
            ["ownerid"] = new EntityReference("team", ownerTeamId),
        };
        FillNewRow(row, seed, name, correlationId);
        if (ended)
        {
            seed.Status = RulesRunStatus.Completed;
            foreach (var (column, value) in FinishFields(seed).Where(f => f.Value is not DBNull))
                row[column] = value;
        }

        // a row of the application's own store, created before what it is about: the candidate, or the first try of a close
        await _entities.CreateAsync(row, ct).ConfigureAwait(false);
    }

    /// <summary>Whether the row at <paramref name="runId"/> is this candidate's open entry; false when there is no row, refused when it is another one.</summary>
    private async Task<bool> IsOpenEntryOfAsync(Guid runId, Guid candidateId, Guid rightId, ProcessingJobType jobType, CancellationToken ct)
    {
        Entity row;
        try
        {
            row = await _entities.RetrieveAsync(RunEntity, runId, ReadColumns, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (RecordContainerResolver.IsRecordNotFoundInChain(ex))
        {
            return false;
        }

        var integrity = IntegrityOf(row, await _entities.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false));
        if (integrity != RunIntegrity.Intact)
            throw new RulesRunRefusedException(runId, TamperedCode, integrity.ToString(), markFailed: false);
        if (row.GetAttributeValue<OptionSetValue>(JobTypeColumn)?.Value != (int)jobType)
            throw new RulesRunRefusedException(runId, TamperedCode, "job_type", markFailed: false);
        return EntryOf(runId, StoredOf(row, integrity)) is { IsOpen: true } entry && entry.Candidate.CandidateId == candidateId && entry.RightId == rightId
            ? true
            : throw new RulesRunRefusedException(runId, TamperedCode, "identity", markFailed: false);
    }

    /// <summary>The candidate's entry; null when there is none or it is not trusted. A fault is thrown.</summary>
    internal virtual async Task<CandidateEntry?> ReadCandidateAsync(Guid candidateId, CancellationToken ct)
    {
        var runId = CandidateRunIdFor(candidateId);
        try
        {
            return await ReadAsync(runId, ct).ConfigureAwait(false) is { } stored ? EntryOf(runId, stored) : null;
        }
        catch (RulesRunRefusedException)
        {
            return null;
        }
    }

    /// <summary>The trusted entries of <paramref name="candidateIds"/>; a candidate without one is not in the answer.</summary>
    internal virtual async Task<IReadOnlyList<CandidateEntry>> ReadCandidatesAsync(IReadOnlyCollection<Guid> candidateIds, CancellationToken ct)
    {
        var found = new List<CandidateEntry>();
        foreach (var some in candidateIds.Chunk(CandidatePageSize))
        {
            var app = await _entities.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
            var query = CandidateRows(app);
            query.Criteria.AddCondition(RunIdColumn, ConditionOperator.In, some.Select(id => (object)CandidateRunIdFor(id)).ToArray());
            found.AddRange(EntriesOf(await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false), app));
        }

        return found;
    }

    /// <summary>
    /// The <paramref name="most"/> trusted entries that were written longest ago, of those that can still change: the open ones, and the ones whose row was
    /// refused. A caller that writes every entry it is given (<see cref="WriteCandidateAsync"/>) reaches them all in turn.
    /// </summary>
    internal virtual async Task<IReadOnlyList<CandidateEntry>> CandidatesToCheckAsync(int most, CancellationToken ct)
    {
        var app = await _entities.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        var query = CandidateRows(app);
        query.TopCount = most;
        var any = query.Criteria.AddFilter(LogicalOperator.Or);
        any.AddCondition(StatusColumn, ConditionOperator.Equal, (int)ProcessingJobStatus.InProgress);
        any.AddCondition(ErrorCodeColumn, ConditionOperator.Equal, CandidateCaseKind.RowRefused);
        query.AddOrder(ModifiedOnColumn, OrderType.Ascending);
        return EntriesOf(await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false), app);
    }

    /// <summary>
    /// The entries whose Action <see cref="CandidateRegisterCheck"/> compares next, each group the ones written longest ago first and at most
    /// <paramref name="most"/>: those that hold a difference, and the finished ones not written since <paramref name="before"/>. The entry of a refused row is
    /// written in every run (<see cref="CandidatesToCheckAsync"/>), so a finished one of those is due by when its Action was last compared, and
    /// at most <paramref name="mostRefused"/> of them are in the second group.
    /// </summary>
    internal virtual async Task<(IReadOnlyList<CandidateEntry> Changed, IReadOnlyList<CandidateEntry> Due)> ActionsToCheckAsync(
        int most, int mostRefused, DateTime before, CancellationToken ct)
    {
        var app = await _entities.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);

        // A refused row's reason stands before a difference in the column, so those entries are read too.
        var changed = CandidateRows(app);
        changed.Criteria.AddCondition(ErrorCodeColumn, ConditionOperator.In, CandidateCaseKind.ActionNotAsConfirmed, CandidateCaseKind.RowRefused);
        var due = CandidateRows(app);
        due.Criteria.AddCondition(StatusColumn, ConditionOperator.Equal, (int)ProcessingJobStatus.Completed);
        due.Criteria.AddCondition(ModifiedOnColumn, ConditionOperator.LessThan, before);

        var read = await FirstAsync(changed).ConfigureAwait(false);
        var holding = read.Where(e => e.Candidate.ActionMismatch is not null).ToList();
        var refused = read.Where(e => e.Candidate.ActionMismatch is null && !e.IsOpen && e.ActionComparedBefore(before)).ToList();
        var ids = holding.Concat(refused).Select(e => e.Candidate.CandidateId).ToHashSet();

        // They come first, so they are limited: however many there are, the others have their turn.
        return (holding, [.. refused.Take(mostRefused), .. (await FirstAsync(due).ConfigureAwait(false)).Where(e => !ids.Contains(e.Candidate.CandidateId))]);

        async Task<List<CandidateEntry>> FirstAsync(QueryExpression query)
        {
            query.TopCount = most;
            query.AddOrder(ModifiedOnColumn, OrderType.Ascending);
            return EntriesOf(await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false), app);
        }
    }

    /// <summary>
    /// The trusted entries that hold a case, and whether there may be others: more than are read, or entries that somebody else changed
    /// (<see cref="AnyCandidateChangedElsewhereAsync"/>).
    /// </summary>
    internal virtual async Task<(IReadOnlyList<CandidateEntry> Entries, bool LeftOut)> CandidateCasesAsync(CancellationToken ct)
    {
        var app = await _entities.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        var query = CandidateRows(app);
        query.Criteria.AddCondition(ErrorCodeColumn, ConditionOperator.NotNull);
        query.PageInfo = new PagingInfo { PageNumber = 1, Count = CandidatePageSize };
        query.AddOrder(RunIdColumn, OrderType.Ascending);
        var rows = 0;
        var entries = new List<CandidateEntry>();
        while (true)
        {
            var page = await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
            rows += page.Entities.Count;
            entries.AddRange(EntriesOf(page, app));
            if (!page.MoreRecords || rows >= MaxCandidateCases)
                return (entries, page.MoreRecords || entries.Count < rows || await AnyCandidateChangedElsewhereAsync(ct).ConfigureAwait(false));
            query.PageInfo = new PagingInfo { PageNumber = query.PageInfo.PageNumber + 1, Count = CandidatePageSize, PagingCookie = page.PagingCookie };
        }
    }

    /// <summary>Whether an entry of this application was last changed by somebody else: it is not used, so what it says is not known.</summary>
    internal virtual async Task<bool> AnyCandidateChangedElsewhereAsync(CancellationToken ct)
    {
        var app = await _entities.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        var query = CandidateRowsCreatedBy(app);
        query.TopCount = 1;
        var other = query.Criteria.AddFilter(LogicalOperator.Or);
        other.AddCondition(ModifiedByColumn, ConditionOperator.NotEqual, app);
        other.AddCondition(ModifiedOnBehalfByColumn, ConditionOperator.NotNull);
        return (await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities.Count > 0;
    }

    /// <summary>Stores <paramref name="next"/> in an entry, open or closed, when it is still as it was read; false when it changed or is gone.</summary>
    internal virtual async Task<bool> WriteCandidateAsync(CandidateEntry read, RunCandidate next, bool open, CancellationToken ct)
    {
        try
        {
            await _entities.UpdateIfRowVersionMatchesAsync(RunEntity, read.State.RunId, read.RowVersion, CandidateFields(read, next, open), ct).ConfigureAwait(false);
            return true;
        }
        catch (DBConcurrencyException)
        {
            return false;
        }
        catch (Exception ex) when (RecordContainerResolver.IsRecordNotFoundInChain(ex))
        {
            return false;
        }
    }

    /// <summary>
    /// Changes the candidate's entry, read again when somebody else writes it in between; false when there is no trusted entry. The entry stays open or closed.
    /// </summary>
    internal virtual async Task<bool> ChangeCandidateAsync(Guid candidateId, Func<RunCandidate, RunCandidate> change, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(change);
        for (var attempt = 0; attempt < ConflictAttempts; attempt++)
        {
            if (await ReadCandidateAsync(candidateId, ct).ConfigureAwait(false) is not { } entry)
                return false;
            if (await WriteCandidateAsync(entry, change(entry.Candidate), entry.IsOpen, ct).ConfigureAwait(false))
                return true;
        }

        throw new InvalidOperationException($"The register entry of candidate {candidateId} kept changing; the write was not applied.");
    }

    /// <summary>
    /// The write that closes the candidate's entry, for the transaction of its finished write; null when there is no trusted open entry or it cannot be read: the
    /// register check closes it later. It applies only while the entry is at the version read here.
    /// </summary>
    internal virtual async Task<UpdateRequest?> CandidateCompletionAsync(Guid candidateId, CancellationToken ct)
    {
        try
        {
            if (await ReadCandidateAsync(candidateId, ct).ConfigureAwait(false) is not { IsOpen: true } entry)
                return null;
            var fields = CandidateFields(entry, Finished(entry.Candidate), open: false);
            return (UpdateRequest)DataverseServiceClientImpl.BuildBulkUpdateTransaction(
                RunEntity, [(entry.State.RunId, fields)], [long.Parse(entry.RowVersion, NumberStyles.None, CultureInfo.InvariantCulture)]).Requests[0];
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-INTAKE] candidate {CandidateId}: its register entry could not be read ({ExceptionType}); it is closed later.", candidateId, ex.GetType().Name);
            return null;
        }
    }

    /// <summary>What an entry holds when its candidate is finished: nothing is left to look after but an event nobody was told about, a choice that was not used, and its Action.</summary>
    internal static RunCandidate Finished(RunCandidate candidate) => candidate with { Stored = true, Deleted = false, RefusedReason = null, Reviewer = null, RefusedReviewer = null };

    private Dictionary<string, object> CandidateFields(CandidateEntry read, RunCandidate next, bool open)
    {
        if (next.CandidateId != read.Candidate.CandidateId)
            throw new ArgumentException("An entry keeps its candidate.", nameof(next));

        // A copy: what the caller read stays what was stored, whether or not the write is applied.
        var state = RulesRunState.TryParse(read.State.Serialize())!;
        state.Candidate = next;
        state.Status = open ? RulesRunStatus.InProgress : RulesRunStatus.Completed;
        state.ErrorCode = next.RefusedReason is not null ? CandidateCaseKind.RowRefused
            : next.Deleted ? CandidateCaseKind.Deleted
            : next.RefusedReviewer is not null ? CandidateCaseKind.ReviewerCannotRead
            : next.ActionMismatch is not null ? CandidateCaseKind.ActionNotAsConfirmed
            : next.EventNotTold ? CandidateCaseKind.EventNotTold
            : next.ChoiceNotUsed is not null ? CandidateCaseKind.ChoiceNotUsed
            : null;
        return open
            ? new Dictionary<string, object> { [ResultColumn] = state.Serialize(), [ErrorCodeColumn] = state.ErrorCode is { } kind ? kind : DBNull.Value }
            : FinishFields(state);
    }

    /// <summary>The entries this application created on nobody's behalf, whoever changed them since.</summary>
    private static QueryExpression CandidateRowsCreatedBy(Guid app)
    {
        var query = new QueryExpression(RunEntity) { ColumnSet = new ColumnSet(ReadColumns) };
        query.Criteria.AddCondition(JobTypeColumn, ConditionOperator.Equal, (int)ProcessingJobType.RulesEvaluation);
        query.Criteria.AddCondition(NameColumn, ConditionOperator.BeginsWith, CandidateNamePrefix);
        query.Criteria.AddCondition(CreatedByColumn, ConditionOperator.Equal, app);
        query.Criteria.AddCondition(CreatedOnBehalfByColumn, ConditionOperator.Null);
        return query;
    }

    /// <summary>The entries that only this application wrote. An entry somebody else changed is not in the way of the others.</summary>
    private static QueryExpression CandidateRows(Guid app)
    {
        var query = CandidateRowsCreatedBy(app);
        query.Criteria.AddCondition(ModifiedByColumn, ConditionOperator.Equal, app);
        query.Criteria.AddCondition(ModifiedOnBehalfByColumn, ConditionOperator.Null);
        return query;
    }

    private static List<CandidateEntry> EntriesOf(EntityCollection rows, Guid app) =>
        [.. rows.Entities.Select(row => EntryOf(row.Id, StoredOf(row, IntegrityOf(row, app)))).OfType<CandidateEntry>()];

    private static CandidateEntry? EntryOf(Guid rowId, StoredRun stored) =>
        stored is { IsIntact: true, IsMarkedTampered: false, RowVersion: { Length: > 0 } version, State: { Candidate: { } candidate } state }
        && state.Status is RulesRunStatus.InProgress or RulesRunStatus.Completed
        && state.RightId != Guid.Empty && candidate.CandidateId != Guid.Empty
        && rowId == CandidateRunIdFor(candidate.CandidateId)
        && IsIdentityOf(state, rowId, Guid.Empty, state.RightId, CandidatePassKey(candidate.CandidateId))
            ? new CandidateEntry(state, version)
            : null;
}
