using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Signals;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>
/// spaarke-ip-module-r1: a stage change into, out of or within Closed that is neither a non-routine close nor a reinstatement: the right's update and the
/// Decision Record that names the person, in ONE transaction by the writer identity.
/// </summary>
internal static partial class IpStageChange
{
    private const string StageTag = "[IP-STAGE-CHANGE]";

    /// <summary>
    /// A close for a routine reason (also another closing stage or reason of a closed right) or a reopening, already checked as the caller
    /// (<paramref name="write"/>). <c>Ended</c> is null when it is saved, and the caller's steps after a write follow. Otherwise it is the answer: 204 when the
    /// right already has this stage and this reason (nothing is written), or a refusal. <c>OutcomeUnknown</c>: whether it was saved is not known.
    /// </summary>
    /// <param name="closedAs">The code of the closed reason the right is stored with; null where there is none.</param>
    /// <param name="reason">The closed reason of the new stage; used only for a stage that closes.</param>
    /// <remarks>
    /// <para>No writer wired, or one that does not answer, is 500 <see cref="IpErrorCodes.CheckFailed"/> before anything is sent. The update is conditional on the
    /// version read in this request and carries <see cref="NonRoutineCloseColumns"/> only (<see cref="BuildCloseUpdate"/>). After a fault the writer looks for
    /// this change's own record first: stored, the change is saved.</para>
    /// <para><b>Component justification (CLAUDE.md section 11).</b> Existing: <see cref="CloseNonRoutineAsync"/> and <see cref="CommitReinstatementAsync"/>. Extension: the
    /// first knows one direction and a reason before is none of its facts; the second needs the office's answers. Cost of doing nothing: the
    /// Decision Record each such change requires has no writer on this path.</para>
    /// </remarks>
    private static async Task<(IResult? Ended, bool OutcomeUnknown)> WriteClosedStateAsync(
        CheckedWrite write, IpStatusRules.IpStage stage, string? closedAs, IpStatusRules.IpClosedReason? reason, IDataverseUserClient user,
        DecisionRecordWriter? records, ILogger logger, string traceId, DateTimeOffset now, CancellationToken ct)
    {
        var (id, stored) = (write.Right.RightId, write.Right.Stored);
        var closes = stage.Lifecycle == IpStatusRules.ClosedLifecycle;
        var change = closes ? "close" : "reopening";
        var storedReason = stored.Values.GetValueOrDefault(IpStatusRules.ClosedReasonColumn) as Guid?;

        if (closes && IsClosed(stored) && Equals(stored.Values.GetValueOrDefault(IpClassificationRules.StageColumn), stage.Id) && storedReason == reason!.Id)
        {
            logger.LogInformation("{Tag} {Id}: already closed for reason {Reason}; nothing written (traceId={TraceId})", StageTag, id, reason.Code, traceId);
            return (Results.NoContent(), false);
        }

        (IResult? Ended, bool OutcomeUnknown) NotRecorded() =>
            (CheckFailed($"The {change} could not be recorded as a Decision, so nothing was changed.", traceId), false);

        if (records is null)
        {
            logger.LogError("{Tag} {Id}: no Decision Record writer for a {Change}; nothing was changed (traceId={TraceId})", StageTag, id, change, traceId);
            return NotRecorded();
        }

        NonRoutineCloseWallHook();

        IpRightStateDecisionRecord record;
        try
        {
            record = await records.BuildIpRightStateDecisionAsync(
                new IpRightStateDecisionRequest(id, write.RowVersion,
                    storedReason is { } before ? new IpClosedReasonRef(before, closedAs ?? string.Empty) : null,
                    closes ? new IpClosedReasonRef(reason!.Id, reason.Code) : null, stage.Id, stage.Code, write.Right.ActingUser, now),
                ct).ConfigureAwait(false);
        }
        catch (DecisionRecordRefusedException ex)
        {
            logger.LogWarning("{Tag} {Id}: the Decision Record of a {Change} could not be built ({Reason}); nothing was changed (traceId={TraceId})",
                StageTag, id, change, ex.Reason, traceId);
            return NotRecorded();
        }

        // The writer's connection and identity first: without them nothing is sent, so that failure is known to have changed nothing.
        if (!await WriterAnswersAsync(id, records, StageTag, "not changed", logger, traceId, ct).ConfigureAwait(false))
            return NotRecorded();

        try
        {
            // Never the request's token: the checks are done, and a caller who disconnects stops neither the write nor what follows it.
            var update = BuildCloseUpdate(id, write.RowVersion, write.Fields);
            await (closes
                ? records.CommitIpRightClosedAsync(record, update, CancellationToken.None)
                : records.CommitIpRightReopenedAsync(record, update, CancellationToken.None)).ConfigureAwait(false);
            return (null, false);
        }
        catch (DecisionRecordRefusedException ex)
        {
            logger.LogWarning("{Tag} {Id}: the {Change} is refused or not confirmed: {Reason} (traceId={TraceId})", StageTag, id, change, ex.Reason, traceId);

            // The record's id is taken by another record while the right has not moved: trying again cannot help (as for a non-routine close).
            if (ex.Reason == DecisionRecordRefusalReason.IpRightStateAlreadyRecorded && await VersionUnmovedAsync(id, stored.Version, user).ConfigureAwait(false))
            {
                logger.LogError("{Tag} {Id}: Decision Record {RecordId} already exists while the right is unchanged; the {Change} is blocked until an "
                    + "administrator resolves it (traceId={TraceId})", StageTag, id, record.RecordId, change, traceId);
                return (IpKeyFieldChange.Problem(StatusCodes.Status500InternalServerError, IpErrorCodes.CloseBlockedByExistingRecord,
                    $"An existing Decision Record blocks this {change}, so nothing was changed. Retrying will not help: ask an administrator to resolve it.",
                    traceId), false);
            }

            return ex.Reason switch
            {
                DecisionRecordRefusalReason.IpRightStateRightChanged or DecisionRecordRefusalReason.IpRightStateAlreadyRecorded =>
                    (IpKeyFieldChange.Problem(StatusCodes.Status409Conflict, IpErrorCodes.ChangeConflict,
                        "The record changed while this change was being checked, so nothing was changed. Reload it and try again.", traceId), false),
                DecisionRecordRefusalReason.CreateFailed when !IpKeyFieldChange.TransactionRefused(ex.InnerException) =>
                    (IpKeyFieldChange.Problem(StatusCodes.Status500InternalServerError, IpErrorCodes.SaveNotConfirmed,
                        "The change could not be confirmed. Reload the record to see whether it was saved before trying again.", traceId), true),
                _ => NotRecorded(),
            };
        }
    }
}
