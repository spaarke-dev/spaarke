using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;

namespace Sprk.Bff.Api.Services.Rules.Execution.Intake;

/// <summary>
/// Compares the register of docket candidates (<c>RunRecorder.Candidate.cs</c>) with their rows and checks their reviewers (spaarke-rules-engine-r1 task 500b). What
/// it finds is kept on the entries, for the cases a docketing administrator sees (<see cref="ICandidateStore.CasesAsync"/>). The schedule is
/// <see cref="CandidateResumeJob"/>.
/// </summary>
/// <remarks>
/// <para><b>Every entry in turn.</b> A run takes the <see cref="EntriesPerRun"/> entries that were written longest ago and writes each of them, whatever it found, so
/// they go behind the others.</para>
/// <para><b>A write that faults</b> is logged, makes the run not successful, and does not stop it. The entry stays among the oldest, so a run reads twice as many
/// entries as it writes: up to <see cref="EntriesPerRun"/> that always fail take nobody's place. <i>Known limit:</i> with more of them the others are reached more
/// slowly, and with <see cref="EntriesRead"/> not at all; for the refused rows, with <see cref="RefusalsPerRun"/>. Every run then says that it was not
/// successful.</para>
/// <para><b>Candidates without an entry that can be used</b> cannot be missed when their row is deleted. They are counted in the log, by the scan that looks for the
/// refused rows (<see cref="DataverseCandidateStore.CountWithoutEntryAsync"/>).</para>
/// <para><b>Deleted.</b> Only an open entry whose candidate was stored, whose row two reads do not find, and whose Action is not there either. A read that faults
/// says nothing. It is logged once, with the write that records it. A row that is found again takes it back.</para>
/// <para><b>The reviewer of a deleted candidate is told</b> (<see cref="CandidateNotifier.TellDeletedAsync"/>) from the entry, after that write and at each later turn,
/// so a fault or an interrupted run loses nothing; a fault makes the run not successful. The entry knows them from the create or from the last turn that met the row,
/// whichever is later: of one who was set or replaced since, it does not know. The case stays on the list whoever was told.</para>
/// <para><b>Refused rows</b> are looked for among all rows first, so one does not wait for its entry's turn; the turn takes the reason back when the row passes the
/// check.</para>
/// <para><b>Reviewers.</b> A definite no is a case. A check that does not answer is none, and leaves an earlier no about the same person.</para>
/// <para><b>Actions.</b> After that the Actions of confirmed candidates are compared with what was confirmed (<c>CandidateRegisterCheck.Actions.cs</c>).</para>
/// <para><b>Repeating a run</b> is safe: it writes only entries, each at the version it was read with, and an entry that changed in between is left for its next
/// turn.</para>
/// </remarks>
internal sealed partial class CandidateRegisterCheck
{
    /// <summary>The most entries one run writes.</summary>
    internal const int EntriesPerRun = 50;

    /// <summary>The most entries one run reads: those past <see cref="EntriesPerRun"/> take the places of the ones whose write faults.</summary>
    internal const int EntriesRead = 2 * EntriesPerRun;

    /// <summary>The most refused rows one run records.</summary>
    internal const int RefusalsPerRun = 200;

    /// <summary>How long an entry may wait for its row. A create does not take that long.</summary>
    internal static readonly TimeSpan StoredWithin = TimeSpan.FromHours(1);

    private readonly DataverseCandidateStore _store;
    private readonly RunRecorder _register;
    private readonly CandidateActionRecorder _recorder;
    private readonly ICandidateAccess _access;
    private readonly CandidateNotifier _notifier;
    private readonly IGenericEntityService _dataverse;
    private readonly TimeProvider _time;
    private readonly ILogger<CandidateRegisterCheck> _logger;

    public CandidateRegisterCheck(
        DataverseCandidateStore store, RunRecorder register, CandidateActionRecorder recorder, ICandidateAccess access, CandidateNotifier notifier,
        IGenericEntityService dataverse, TimeProvider time, ILogger<CandidateRegisterCheck> logger)
    {
        _notifier = notifier ?? throw new ArgumentNullException(nameof(notifier));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _register = register ?? throw new ArgumentNullException(nameof(register));
        _recorder = recorder ?? throw new ArgumentNullException(nameof(recorder));
        _access = access ?? throw new ArgumentNullException(nameof(access));
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>One run. False when the register or the rows could not be read, an entry could not be written, or a fault kept a reviewer from being told; the next run does it.</summary>
    internal async Task<bool> RunAsync(CancellationToken ct)
    {
        try
        {
            var (refused, unfinished) = await _store.SurveyAsync(ct).ConfigureAwait(false);
            var faulted = await RecordRefusalsAsync(refused, ct).ConfigureAwait(false);
            var withoutEntry = await _store.CountWithoutEntryAsync(unfinished, ct).ConfigureAwait(false);
            if (await _register.AnyCandidateChangedElsewhereAsync(ct).ConfigureAwait(false))
                _logger.LogWarning("[RULES-INTAKE] at least one register entry was changed by somebody else and is not used.");

            var entries = await _register.CandidatesToCheckAsync(EntriesRead, ct).ConfigureAwait(false);
            var rows = await _store.LookAsync([.. entries.Select(e => e.Candidate.CandidateId)], ct).ConfigureAwait(false);
            var (done, notStored, unknown, notTold) = (0, 0, 0, 0);
            foreach (var entry in entries)
            {
                if (done == EntriesPerRun)
                    break;
                notStored += entry.Candidate.Stored || rows.ContainsKey(entry.Candidate.CandidateId) ? 0 : 1;
                var (known, written, told) = await CheckAsync(entry, rows, ct).ConfigureAwait(false);
                unknown += known ? 0 : 1;
                done += written ? 1 : 0;
                faulted += written ? 0 : 1;
                notTold += told ? 0 : 1;
            }

            _logger.LogInformation(
                "[RULES-INTAKE] register check: {Entries} entries, {NotStored} without a stored candidate, {Unknown} not known this time, {Faulted} not written, {NotTold} notices to try again; {WithoutEntry} open candidates without an entry that can be used.",
                done, notStored, unknown, faulted, notTold, withoutEntry);
            return await CheckActionsAsync(ct).ConfigureAwait(false) && faulted + notTold == 0;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogError("[RULES-INTAKE] the register of candidates could not be checked ({ExceptionType}).", ex.GetType().Name);
            return false;
        }
    }

    /// <summary>Keeps the reason of every refused row on its candidate's entry, when there is a trusted one. Answers how many writes faulted.</summary>
    private async Task<int> RecordRefusalsAsync(IReadOnlyDictionary<Guid, string> refused, CancellationToken ct)
    {
        var entries = await _register.ReadCandidatesAsync([.. refused.Keys], ct).ConfigureAwait(false);
        if (refused.Count > entries.Count)
            _logger.LogWarning("[RULES-INTAKE] {Count} refused candidate rows have no register entry that can be used.", refused.Count - entries.Count);
        var (done, faulted) = (0, 0);
        foreach (var entry in entries.Where(e => e.Candidate.RefusedReason != refused[e.Candidate.CandidateId]))
        {
            if (done == RefusalsPerRun || faulted == RefusalsPerRun)
                break;
            var next = entry.Candidate with { Stored = true, RefusedReason = refused[entry.Candidate.CandidateId] };
            if (await WriteAsync(entry, next, entry.IsOpen, ct).ConfigureAwait(false) is null)
                faulted++;
            else
                done++;
        }

        return faulted;
    }

    /// <summary>Writes one entry: whether it was as it was read (<see cref="RunRecorder.WriteCandidateAsync"/>), or null when the write faulted, which is logged here.</summary>
    private async Task<bool?> WriteAsync(CandidateEntry entry, RunCandidate next, bool open, CancellationToken ct)
    {
        try
        {
            return await _register.WriteCandidateAsync(entry, next, open, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogError("[RULES-INTAKE] candidate {CandidateId}: its register entry could not be written ({ExceptionType}).", next.CandidateId, ex.GetType().Name);
            return null;
        }
    }

    /// <summary>Looks at one entry and writes it. Known: whether everything about it could be told. Written: whether its write did not fault. Told:
    /// whether no fault kept the reviewer of a deleted candidate from being told.</summary>
    private async Task<(bool Known, bool Written, bool Told)> CheckAsync(CandidateEntry entry, IReadOnlyDictionary<Guid, CandidateRowVerdict> rows, CancellationToken ct)
    {
        var (next, open, known) = (entry.Candidate, entry.IsOpen, true);
        try
        {
            (next, open, known) = rows.TryGetValue(next.CandidateId, out var row)
                ? await FoundAsync(entry, row, ct).ConfigureAwait(false)
                : await MissingAsync(entry, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-INTAKE] candidate {CandidateId}: its register entry could not be checked ({ExceptionType}).", next.CandidateId, ex.GetType().Name);
            known = false;
        }

        var stamped = next with { CheckedAt = RulesRunState.FormatInstant(NodaTime.Instant.FromDateTimeOffset(_time.GetUtcNow())) };
        var written = await WriteAsync(entry, stamped, open, ct).ConfigureAwait(false);
        if (written == true && next.Deleted && !entry.Candidate.Deleted)
        {
            _logger.LogError("[RULES-INTAKE] candidate {CandidateId} of right {RightId}: its row was deleted before it was decided.", next.CandidateId, entry.RightId);
        }

        var told = written != true || !next.Deleted
            || (await _notifier.TellDeletedAsync(next.CandidateId, entry.RightId, next.Reviewer, ct).ConfigureAwait(false)).Faults == 0;
        return (known, written is not null, told);
    }

    private async Task<(RunCandidate Next, bool Open, bool Known)> FoundAsync(CandidateEntry entry, CandidateRowVerdict row, CancellationToken ct)
    {
        var found = entry.Candidate with { Stored = true, Deleted = false };
        if (row.Row?.Candidate is not { } candidate)
        {
            // Without its payload one row does not say whether the column is readable at all: SurveyAsync decides that over all rows.
            return (row.Reason == CandidateRow.PayloadMissing ? found : found with { RefusedReason = row.Reason }, entry.IsOpen, true);
        }

        if (candidate.IsFinished)
            return (RunRecorder.Finished(found), false, true);

        found = found with { RefusedReason = null, Reviewer = candidate.OwnerId };
        if (candidate.OwnerId is not { } reviewer)
            return (found with { RefusedReviewer = null }, entry.IsOpen, true);
        try
        {
            var mayRead = await _access.CanUserReadAsync(candidate.RightId, reviewer, ct).ConfigureAwait(false);
            return (found with { RefusedReviewer = mayRead ? null : reviewer }, entry.IsOpen, true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return (found with { RefusedReviewer = found.RefusedReviewer == reviewer ? reviewer : null }, entry.IsOpen, false);
        }
    }

    private async Task<(RunCandidate Next, bool Open, bool Known)> MissingAsync(CandidateEntry entry, CancellationToken ct)
    {
        var candidate = entry.Candidate;
        if (!candidate.Stored)
            return (candidate, entry.IsOpen && !entry.OpenedBefore(_time.GetUtcNow() - StoredWithin), true);
        if (!entry.IsOpen)
            return (RunRecorder.Finished(candidate), false, true);
        if (candidate.Deleted || !await IsGoneAsync(candidate.CandidateId, ct).ConfigureAwait(false))
            return (candidate, true, true);

        // Its Action is there: it was decided, and only the last write to it is missing.
        return await _recorder.HasHolderAsync(candidate.CandidateId, ct).ConfigureAwait(false)
            ? (RunRecorder.Finished(candidate), false, true)
            : (candidate with { Deleted = true, RefusedReason = null, RefusedReviewer = null }, true, true);
    }

    /// <summary>Whether a read by id says that the row does not exist. Any other failure is thrown.</summary>
    private async Task<bool> IsGoneAsync(Guid candidateId, CancellationToken ct)
    {
        try
        {
            await _dataverse.RetrieveAsync(EngineEventColumns.Table, candidateId, [EngineEventColumns.Table + "id"], ct).ConfigureAwait(false);
            return false;
        }
        catch (Exception ex) when (RecordContainerResolver.IsRecordNotFoundInChain(ex))
        {
            return true;
        }
    }
}
