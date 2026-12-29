using System.Data;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip.Registration;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip.Engine;
using Sprk.Bff.Api.Services.Signals;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>A base date that was saved on a right: the right and its filing type, the column, the date it replaced, the date the right has now, and the person
/// who changed it.</summary>
internal sealed record IpSavedDate(Guid RightId, Guid FilingTypeId, string Column, DateOnly Replaced, DateOnly Date, Guid PersonId);

/// <summary>
/// The move of a creating Action that was created between the read of its right's Actions and the write of the right's date. Its transaction holds the Action's
/// base date and the change request of it, never the right. Its callers are <see cref="IpBaseDateChange"/> and <see cref="IpPctFilingDateCorrection.CopyAsync"/>.
/// Where none may move, after a date was cleared and after a key-field change with another date, it is only looked for (<see cref="LateActionThereAsync"/>), as is
/// one on any other date than the right's after a parent change whose owner was not settled (<see cref="ActionOnAnotherDateAsync"/>);
/// whether the Action may be moved is decided by <see cref="IpPctFilingDateCorrection.ActionToMoveAsync"/>.
/// </summary>
internal static class IpLateActionMove
{
    /// <summary>The change request of a late move could not be made.</summary>
    internal const string NotRecordedCode = "ip_date_copy.not_recorded";

    /// <summary>The log code of an Action that was moved after its right's date was saved (Information, counted).</summary>
    internal const string LateActionMovedCode = "ip_date_copy.late_action_moved";

    /// <summary>The log code of an Action that runs from the replaced date and stays on it, after its right's date was saved.</summary>
    internal const string LateActionLeftCode = "ip_date_copy.late_action_left";

    /// <summary>
    /// After a right's date was saved and no Action moves for it: whether a creating Action of <paramref name="filingTypeId"/> is there that runs from the date that
    /// was replaced, one that was created since the Actions were read before the write. The Actions are read once more; nothing is written. True also when that could
    /// not be read. It never throws and does not end with the request: the right is saved.
    /// </summary>
    internal static async Task<bool> LateActionThereAsync(
        IpRecordLookup read, IGenericEntityService entities, Guid rightId, Guid filingTypeId, string column, DateOnly replaced, ILogger logger)
    {
        string? why = null;
        try
        {
            if ((await IpCreatingActionWriter.ReadActionsOfAsync(entities, rightId, CancellationToken.None).ConfigureAwait(false))
                .All(a => IpCreatingActionWriter.BaseDateOf(a) != replaced))
            {
                return false;
            }

            // The one decision which Action is the filing type's and runs from the column; its update is not sent.
            var (move, code) = await IpPctFilingDateCorrection.ActionToMoveAsync(read, entities, rightId, filingTypeId, column, replaced,
                replaced.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified), CancellationToken.None).ConfigureAwait(false);
            if (move is null && code is null)
                return false;
            why = code ?? LateActionLeftCode;
        }
        catch (Exception ex)
        {
            why = ex.GetType().Name;
        }

        logger.LogWarning("[IP-PCT-DATE] {Id}: the right's date is saved, a creating action may run from the replaced one | Code: {Code}", rightId, why);
        return true;
    }

    /// <summary>
    /// Whether a creating Action of <paramref name="filingTypeId"/> runs from another date than <paramref name="held"/>, the one the right has in
    /// <paramref name="column"/> now. The Actions are read once more; nothing is written. True also when that could not be read. It never throws.
    /// </summary>
    internal static async Task<bool> ActionOnAnotherDateAsync(
        IpRecordLookup read, IGenericEntityService entities, Guid rightId, Guid filingTypeId, string column, DateOnly? held, ILogger logger, CancellationToken ct)
    {
        string? why;
        try
        {
            if ((await IpCreatingActionWriter.ReadActionsOfAsync(entities, rightId, ct).ConfigureAwait(false)).All(a => IpCreatingActionWriter.BaseDateOf(a) == held))
                return false;

            // The one decision which Action is the filing type's and runs from the column; its update is not sent.
            (_, why) = await IpPctFilingDateCorrection.ActionToMoveAsync(read, entities, rightId, filingTypeId, column, held, DateTime.MinValue, ct).ConfigureAwait(false);
            if (why is null)
                return false;
        }
        catch (Exception ex)
        {
            why = ex.GetType().Name;
        }

        logger.LogWarning("[IP-PCT-DATE] {Id}: a creating action may run from another date than the right has | Code: {Code}", rightId, why);
        return true;
    }

    /// <summary>
    /// After a right's date was saved while no creating Action was there to move with it: an Action that was created in between, from the date that was replaced,
    /// gets the right's date, in a transaction of its own with a change request of its own. <c>null</c>: nothing is left to do, because none runs from that date
    /// or it was moved. Else one is there and was not moved, and why.
    /// </summary>
    /// <remarks>The Action is read with its version, then the right, then the write is sent: it goes on only while the right holds the date that was saved. Where
    /// the right is changed after that read, the rules engine refuses the Action whose date is not its right's. The right is saved whatever comes of it, so
    /// everything but a cancellation of <paramref name="ct"/> is an answer.</remarks>
    internal static async Task<string?> MoveLateActionAsync(
        IpRecordLookup read, IGenericEntityService entities, IConfiguration configuration, IpSavedDate saved, WriteTimeLimit limit, ILogger logger, CancellationToken ct)
    {
        string Left(string code, Exception? ex = null)
        {
            logger.LogWarning("[IP-PCT-DATE] {Id}: the right's date is saved, its creating action was not moved | Code: {Code} | Fault: {Fault}",
                saved.RightId, code, ex?.GetType().Name);
            return code;
        }

        try
        {
            if ((await IpCreatingActionWriter.ReadActionsOfAsync(entities, saved.RightId, ct).ConfigureAwait(false))
                .All(a => IpCreatingActionWriter.BaseDateOf(a) != saved.Replaced))
            {
                return null;
            }

            var (move, code) = await IpPctFilingDateCorrection.ActionToMoveAsync(read, entities, saved.RightId, saved.FilingTypeId, saved.Column, saved.Replaced,
                saved.Date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified), ct).ConfigureAwait(false);
            if (code is not null)
                return Left(code);
            if (move is null)
                return null;

            var changeId = Guid.NewGuid();
            var (row, refusal) = await IpBaseDateChange.ChangeRowAsync("[IP-PCT-DATE]", saved.RightId, changeId, [IpFactsChangeKind.ActionDate], null,
                saved.PersonId, entities, configuration, logger, changeId.ToString("D"), ct).ConfigureAwait(false);
            if (refusal is not null)
                return Left(NotRecordedCode);

            if (await IpKeyFieldChange.StoredBaseDateAsApplicationAsync(saved.RightId, saved.Column, entities, ct).ConfigureAwait(false) is not { } right)
                return Left(IpPctFilingDateCorrection.NotReadCode);
            // Set back meanwhile: the Action runs from the date the right has. Changed to a third one: that change has its own request.
            if (right.Date == saved.Replaced)
                return null;
            if (right.Date != saved.Date)
                return Left(IpPctFilingDateCorrection.VersionMovedCode);

            using var send = limit.StartSend(ct);
            await entities.ExecuteTransactionAsync([move, row!], send.Token).ConfigureAwait(false);
            logger.LogInformation("[IP-PCT-DATE] {Id}: the creating action follows the right's saved date | ActionId: {ActionId} | Code: {Code} | ChangeId: {ChangeId}",
                saved.RightId, move.Target.Id, LateActionMovedCode, changeId);
            return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return Left(ex is DBConcurrencyException || SignalWriter.IsConcurrencyVersionMismatch(ex) ? IpPctFilingDateCorrection.VersionMovedCode : IpPctFilingDateCorrection.FaultCode, ex);
        }
    }
}
