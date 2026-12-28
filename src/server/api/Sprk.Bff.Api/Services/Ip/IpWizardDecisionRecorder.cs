using System.Text.Json.Nodes;
using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Signals;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 037b slice b3b: THE one caller of <see cref="DecisionRecordWriter.WriteIpFamilyWizardDecisionAsync"/> (IL-pinned by
/// <c>IpFamilyWizardDecisionCallSiteGuardTests</c>): a final wizard run's Decision Record, built from the run row only, then shared. Its own
/// callers are pinned to exactly two (uac-r2 b3b pass-1 pre-review ruling 2, 2026-12-15): the run-completion job
/// (<c>IpWizardRunCompletionJobHandler.RecordDecisionAsync</c>, Completed and the job's Failed) and the commit's Failed record
/// (<c>IpFamilyWizardService.RecordFailedAsync</c>, a member create that faulted).
/// </summary>
/// <remarks>
/// <para><b>Component justification (CLAUDE.md §11).</b> (1) Existing: the run-completion job's record method (b3b), which held this code.
/// (2) Extension: the commit path has no service provider and is not the job, so the job's private method is moved here, unchanged, rather
/// than copied into the commit. (3) Cost of doing nothing: a run the commit leaves Failed gets no Decision Record (uac-r2 ruling 2 did not
/// accept that as a known limit), or the record's building and refusals are written twice and drift. No DI registration: a static helper
/// over the writer and the share synchronizer its callers hold.</para>
/// </remarks>
internal static class IpWizardDecisionRecorder
{
    private const string DecisionRecordTable = "sprk_decisionrecord";

    /// <summary>
    /// The run's Decision Record for its final status. <paramref name="run"/> is the row as the run writer read it, as the application (the
    /// job's re-read, or the commit's read with the progress it then wrote). Answers <c>null</c> when the record was written or was already
    /// recorded, else the refusal code (nothing written). Refusals, before any write: no row; a run key that is not <paramref name="runId"/> or
    /// inputs that are not the inputs the hash names; a run that is not Completed or Failed; a row with no systemuser requester (the decider,
    /// A); a member list that cannot be read; the writer's permanent refusal (<see cref="IpWizardRunCompletionJobHandler.RecordRefusedCode"/>).
    /// Every value comes from the row: the created rights and the refused members from its member list (a code off the allow-list is stored as
    /// <see cref="IpRefusalCodes.CheckFailed"/>; no other row's id; a member the job dropped, marked
    /// <see cref="IpWizardRunCompletionJobHandler.MemberDroppedProperty"/>, in neither list), the drop count from its member entries, the completer only from
    /// <see cref="IpWizardRunRow.CompletedBy"/> (a Completed row's; never the stored pending completer). Then
    /// <see cref="SecureChildShareSynchronizer.SyncChildAsync(string, Guid, CancellationToken)"/> on the record, written or already recorded.
    /// A writer fault, or a writer refusal that a retry may clear, throws for the caller.
    /// </summary>
    internal static async Task<string?> RecordAsync(
        Guid runId, IpWizardRunRow? run, DecisionRecordWriter writer, SecureChildShareSynchronizer share, ILogger logger, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(share);
        ArgumentNullException.ThrowIfNull(logger);
        if (run is null)
            return IpWizardRunCompletionJobHandler.RunNotFoundCode;
        if (run.RunId != runId || !string.Equals(IpWizardRunWriter.InputsHashOf(run.InputsJson), run.InputsHash, StringComparison.Ordinal))
            return IpWizardRunCompletionJobHandler.RunNotBindableCode;
        if (run.Status is not (IpWizardRunStatus.Completed or IpWizardRunStatus.Failed))
            return IpWizardRunCompletionJobHandler.RunNotFinalCode;
        // uac-r2 037a-accepted condition (4): a run with no person decider is refused (the writer refuses an empty decider as well).
        if (IpWizardLinkWriter.RequesterOf(run) is not { } decider)
            return IpWizardLinkWriter.NoRequesterCode;
        if (!IpWizardRunCompletionJobHandler.TryReadMembers(run.MembersJson, out var members)
            || members.Any(m => m["index"] is not JsonValue i || !i.TryGetValue<int>(out _)))
        {
            return IpWizardRunCompletionJobHandler.InputsUnreadableCode;
        }

        var created = new List<Guid>();
        var refused = new List<IpFamilyWizardRefusedMember>();
        var linkDrops = 0;
        foreach (var member in members.OrderBy(m => (int)m["index"]!))
        {
            if (member[IpWizardRunCompletionJobHandler.MemberLinkDropsProperty] is JsonValue d && d.TryGetValue<int>(out var count) && count > 0)
                linkDrops += count;
            if (member["rightId"] is JsonValue r && r.TryGetValue<string>(out var rightText) && Guid.TryParse(rightText, out var rightId))
            {
                // uac-r2 b3b pass 1 (F4): a member the job dropped keeps its right id on the row but is not one of the run's created rights:
                // it is in the drop count only, never listed as created.
                if (member[IpWizardRunCompletionJobHandler.MemberDroppedProperty] is not JsonValue x || !x.TryGetValue<bool>(out var dropped) || !dropped)
                    created.Add(rightId);
                continue;
            }

            var code = member["code"] is JsonValue c && c.TryGetValue<string>(out var codeText) ? codeText : null;
            refused.Add(new IpFamilyWizardRefusedMember(
                (int)member["index"]!,
                member["memberKey"] is JsonValue k && k.TryGetValue<string>(out var key) ? key : null,
                code is not null && DecisionRecordWriter.IpFamilyWizardStorableRefusalCodes.Contains(code) ? code : IpRefusalCodes.CheckFailed));
        }

        var request = new IpFamilyWizardDecisionRecordRequest(
            run.RunId, run.FamilyId, run.BasisRightId ?? Guid.Empty, run.Action, decider, created, refused, run.Status,
            CompletedByUserId: run.CompletedBy, LinkDropCount: linkDrops);
        DecisionRecordWriteResult written;
        try
        {
            written = await writer.WriteIpFamilyWizardDecisionAsync(request, ct).ConfigureAwait(false);
        }
        catch (DecisionRecordRefusedException refusal) when (refusal.Reason == DecisionRecordRefusalReason.ReviewInvalid)
        {
            return IpWizardRunCompletionJobHandler.RecordRefusedCode;
        }

        logger.LogInformation("[IP-WIZARD-DECISION] run {RunRef}: Decision Record {RecordId} {Outcome} | Final: {FinalStatus} | Created: {Created} | Refused: {Refused} | Drops: {Drops}",
            IpWizardRunTokenProtector.RunReference(runId), written.RecordId, written.AlreadyRecorded ? "already recorded" : "written",
            IpFamilyWizardDecisionKey.StatusText(run.Status), created.Count, refused.Count, linkDrops);
        await ShareAsync(runId, written.RecordId, share, logger).ConfigureAwait(false);
        return null;
    }

    /// <summary>b3b (uac-r2 037a-accepted condition 3): the record's inline share, after both Written and AlreadyRecorded (a retry may follow an
    /// attempt that stopped before its share), through uac-r2's per-child mirror. App-only, <see cref="CancellationToken.None"/> (the record is
    /// committed). Never throws: an incomplete or faulted share is logged (the run reference and codes only) and left to the scheduled reconcile.</summary>
    private static async Task ShareAsync(Guid runId, Guid recordId, SecureChildShareSynchronizer share, ILogger logger)
    {
        try
        {
            var shared = await share.SyncChildAsync(DecisionRecordTable, recordId, CancellationToken.None).ConfigureAwait(false);
            if (shared.Status is SecureChildShareSyncStatus.Failed or SecureChildShareSyncStatus.Incomplete)
            {
                logger.LogWarning("[IP-WIZARD-DECISION] run {RunRef}: the Decision Record's share did not complete ({Status}); the reconcile completes it | Code: {Code}",
                    IpWizardRunTokenProtector.RunReference(runId), shared.Status, IpWizardRunCompletionJobHandler.RecordShareIncompleteCode);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning("[IP-WIZARD-DECISION] run {RunRef}: the Decision Record's share stopped ({ExceptionType}); the reconcile completes it | Code: {Code}",
                IpWizardRunTokenProtector.RunReference(runId), ex.GetType().Name, IpWizardRunCompletionJobHandler.RecordShareIncompleteCode);
        }
    }
}
