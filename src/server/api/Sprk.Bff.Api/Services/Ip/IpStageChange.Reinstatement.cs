using System.Globalization;
using System.Text.Json;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip.Registration;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Signals;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 064 slice R1a: the ONE way a right closed as LAPSED goes back to an active stage
/// (<c>POST /api/ip/rights/{id}/reinstate</c>), its preview (<c>GET /api/ip/rights/{id}/reinstatement</c>), and the stage route's rule that sends such
/// a right here (<see cref="ReinstatementRequiredAsync"/>).
/// </summary>
/// <remarks>
/// <para><b>Available when the rules engine takes a reinstatement.</b> Both routes ask <see cref="Engine.IpRulesEngineCapabilities.TakesReinstatement"/> after the
/// request's shape and the caller's access to the right, and before anything else (<see cref="NotAvailableRefusal"/>): until it is true they answer 409
/// <see cref="IpErrorCodes.ReinstatementNotAvailable"/>, for a repeat of a recorded reinstatement too, no renewal and no Decision Record is read and nothing is
/// written. Not wired, or no answer, is a no. Enforced by: <c>IpReinstatementAvailabilityGuardTests</c>.</para>
/// <para><b>The renewal rows follow the caller's rights</b> (<see cref="RenewalsRefusalAsync"/>), here and on the stage route: asked before anything of them is
/// used, and a no is the answer for a right that is not found.</para>
/// <para><b>Checked as the caller, exactly as the stage change.</b> The right is read as the caller, their Write and Append on it are confirmed before
/// any rule, the classification, status and base-date rules run on the right as it will be, and their AppendTo on the stage is confirmed. Then the
/// right's renewal history is read as the application. Then the writer identity writes the right and its Decision Record in ONE transaction,
/// conditional on the version the caller saw (<see cref="DecisionRecordWriter.CommitIpReinstateAsync"/>).</para>
/// <para><b>What the person was shown is what is recorded.</b> The lapsed period is worked out by the server
/// (<see cref="IpReinstatementRules.LapsedPeriod"/>) and must be the one the request says was shown; otherwise nothing is written.</para>
/// <para><b>A repeat.</b> The record's id comes from the right and the version the caller sends, not the version stored now. So the same request sent
/// again finds the record its first try wrote, although that try moved the version. The record is used only when
/// <see cref="IpReinstatementRecord.ReadAsync"/> trusts it. Same person and same answers: success, and both raises again (each is idempotent),
/// unless the right is Closed again (at a version after the one sent): then nothing is raised, because the reinstatement it repeats no longer stands. Anything else is a conflict. Known limit: a repeat sent after the right has lapsed a second time still answers success, for the reinstatement it
/// names. For the same person and the same answers the steps after the commit run for the record found (<see cref="DecisionRecordWriter.FinishStoredIpReinstateAsync"/>), also when the right is Closed again: they concern the record. A transaction that got no answer is 500 <see cref="IpErrorCodes.ReinstatementNotConfirmed"/> without a read of the record; a repeat finds it.</para>
/// <para><b>The date of the office's decision</b> is not before the date the right starts from (<see cref="BeforeTheRightRefusalAsync"/>) and not before
/// the due date of the lapsed period found (<see cref="LapsedPeriodAsync"/>): one rule for the preview and the reinstatement. The same day is
/// allowed, and a date the right or the row does not have sets no bound.</para>
/// <para><b>Dates.</b> A date is in the future when it is after today in every time zone; nobody's "today" is refused.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> Existing: <see cref="ApplyAsync"/>. Extension: this is a part of the same type and uses
/// its checks and its move rules; the stage route's body has no place for the office's date or the fee, and its write records no decision for a
/// reopen. Cost of doing nothing: a lapsed right goes back to an active stage with no record of the fee, and nobody is asked about it.</para>
/// </remarks>
internal static partial class IpStageChange
{
    /// <summary>The code of the stage a right waits in while a lapse is expected. A reinstatement never goes there.</summary>
    internal const string WillLapseStageCode = "WILL_LAPSE";

    private const string ReinstateTag = "[IP-REINSTATE]";

    private const string AlreadyReinstatedDetail =
        "This right is already reinstated, so nothing was changed. Reload it to see how.";

    private const string ConflictDetail =
        "The record changed while this change was being checked, so nothing was changed. Reload it and try again.";

    /// <summary>The parsed request: the answers, and the row version the caller saw (digits, as Dataverse writes it).</summary>
    internal sealed record Reinstatement(IpReinstatementAnswers Answers, string RowVersion);

    /// <summary>What the preview answers. <paramref name="LapsedPeriod"/> null: none was found.</summary>
    internal sealed record ReinstatementPreview(
        int? LapsedPeriod, string? LapsedPeriodDueDate, bool? LapsedPeriodOpen, bool HasDesignItemRows, string RowVersion);

    /// <summary>The request's shape (no I/O): the parsed request, or what is wrong with it in words for the person. Pure.</summary>
    internal static (Reinstatement? Request, string? Problem) ParseReinstatement(JsonElement body, DateTimeOffset now)
    {
        if (body.ValueKind != JsonValueKind.Object)
            return (null, "The request must be a JSON object.");

        Guid? stage = null;
        DateOnly? reinstatedOn = null, feeDate = null;
        string? fee = null, feeDateKind = null, rowVersion = null;
        int? shown = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in body.EnumerateObject())
        {
            var (name, value) = (property.Name, property.Value);
            if (!seen.Add(name))
                return (null, $"'{name}' is named twice.");
            switch (name)
            {
                case "stageId":
                    if (!TryLookup(value, out stage) || stage is null)
                        return (null, "'stageId' must be the id of a stage.");
                    break;
                case "reinstatedOn":
                    if (!TryDate(value, out reinstatedOn) || reinstatedOn is null)
                        return (null, "'reinstatedOn' must be a date as yyyy-MM-dd.");
                    break;
                case "fee":
                    fee = value.ValueKind == JsonValueKind.String ? value.GetString() : null;
                    break;
                case "feeDate":
                    if (!TryDate(value, out feeDate))
                        return (null, "'feeDate' must be a date as yyyy-MM-dd, or null.");
                    break;
                case "feeDateKind":
                    if (value.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
                        return (null, "'feeDateKind' must be PAY_BY, FOLLOW_UP or null.");
                    feeDateKind = value.GetString();
                    break;
                case "shownLapsedPeriod":
                    if (value.ValueKind == JsonValueKind.Null)
                        break;
                    if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var period) || period < 1)
                        return (null, "'shownLapsedPeriod' must be the period that was shown, or null when none was found.");
                    shown = period;
                    break;
                case "rowVersion":
                    if (value.ValueKind != JsonValueKind.String
                        || !long.TryParse(value.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var version))
                    {
                        return (null, "'rowVersion' must be the version the preview answered.");
                    }

                    rowVersion = version.ToString(CultureInfo.InvariantCulture);
                    break;
                default:
                    return (null, $"'{name}' is not part of a reinstatement.");
            }
        }

        foreach (var required in (string[])["stageId", "reinstatedOn", "fee", "shownLapsedPeriod", "rowVersion"])
        {
            if (!seen.Contains(required))
                return (null, $"'{required}' is required.");
        }

        var answers = new IpReinstatementAnswers(stage!.Value, reinstatedOn!.Value, fee ?? string.Empty, feeDate, feeDateKind, shown);
        if (answers.Problem() is { } problem)
            return (null, problem);
        if (answers.ReinstatedOn > IpOfficeLocalDate.LatestToday(now))
            return (null, "'reinstatedOn' cannot be in the future.");
        return answers.Fee == IpReinstatementAnswers.Paid && answers.FeeDate > IpOfficeLocalDate.LatestToday(now)
            ? (null, "'feeDate' cannot be in the future when the fee was paid.")
            : (new Reinstatement(answers, rowVersion!), null);
    }

    private static bool TryDate(JsonElement value, out DateOnly? date)
    {
        date = null;
        if (value.ValueKind == JsonValueKind.Null)
            return true;
        if (value.ValueKind != JsonValueKind.String
            || !DateOnly.TryParseExact(value.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            return false;
        }

        date = parsed;
        return true;
    }

    // =====================================================================================
    // Whether a right can be reinstated here
    // =====================================================================================

    private const string NotAvailableDetail = "Reinstating a right is not available yet.";

    /// <summary>The refusal while the rules engine does not take a reinstatement; <c>null</c> when it does.</summary>
    private static IResult? NotAvailableRefusal(Guid id, Func<Engine.IIpRulesEngineGateway?>? resolveGateway, ILogger logger, string traceId) =>
        TakesReinstatement(id, resolveGateway, logger, traceId)
            ? null
            : Refuse(id, StatusCodes.Status409Conflict, IpErrorCodes.ReinstatementNotAvailable, NotAvailableDetail, logger, traceId);

    /// <summary>What the rules engine's gateway says of a reinstatement. Only a clear yes is a yes.</summary>
    private static bool TakesReinstatement(Guid id, Func<Engine.IIpRulesEngineGateway?>? resolveGateway, ILogger logger, string traceId)
    {
        try
        {
            return resolveGateway?.Invoke()?.Capabilities.TakesReinstatement == true;
        }
        catch (Exception ex)
        {
            logger.LogError("{Tag} {Id}: whether a reinstatement is available was not answered ({ExceptionType}) (traceId={TraceId})",
                ReinstateTag, id, ex.GetType().Name, traceId);
            return false;
        }
    }

    // =====================================================================================
    // The preview
    // =====================================================================================

    /// <summary>What a reinstatement on <paramref name="reinstatedOn"/> would record about the lapse. Writes nothing. Asked only by someone who may
    /// change the right: the caller's Write and Append come first, as for the reinstatement itself, and then whether a right can be reinstated here.</summary>
    internal static async Task<IResult> PreviewReinstatementAsync(
        Guid id, string? reinstatedOn, IDataverseUserClient user, IGenericEntityService entities, IpBaseDateChange.WriteAccess? access,
        IpClosedByMistakeReader mistakes, ILogger logger, string traceId, CancellationToken ct, TimeProvider? clock = null,
        Func<Engine.IIpRulesEngineGateway?>? resolveGateway = null)
    {
        if (!DateOnly.TryParseExact(reinstatedOn, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var on))
            return Refuse(id, StatusCodes.Status400BadRequest, IpErrorCodes.ReinstatementInvalid, "'reinstatedOn' must be a date as yyyy-MM-dd.", logger, traceId);
        if (on > IpOfficeLocalDate.LatestToday((clock ?? TimeProvider.System).GetUtcNow()))
            return Refuse(id, StatusCodes.Status400BadRequest, IpErrorCodes.ReinstatementInvalid, "'reinstatedOn' cannot be in the future.", logger, traceId);

        var (stored, readFailure) = await IpKeyFieldChange.ReadStoredAsync(
            IpFamilyInvariant.RightTable, id, user, logger, ReinstateTag, traceId, ct, IpBaseDateRule.BaseDateColumns).ConfigureAwait(false);
        if (readFailure is not null)
            return readFailure;
        var (onRight, notHeld) = await CallerOnRight.CheckRightAsync(id, stored!, access, user, entities, logger, traceId, ct).ConfigureAwait(false);
        if (notHeld is not null)
            return notHeld;
        stored = onRight!.Stored;
        if (NotAvailableRefusal(id, resolveGateway, logger, traceId) is { } notAvailable)
            return notAvailable;
        if (await RenewalsRefusalAsync(onRight, access, IpRenewalDecisionWriter.PersonCloseRowColumns, entities, logger, traceId, ct).ConfigureAwait(false) is { } notReadable)
            return notReadable;
        if (await NotLapsedRefusalAsync(id, stored!, user, entities, logger, traceId, ct).ConfigureAwait(false) is { } notLapsed)
            return notLapsed;
        if (await BeforeTheRightRefusalAsync(id, stored!, on, user, logger, traceId, ct).ConfigureAwait(false) is { } beforeTheRight)
            return beforeTheRight;

        var (lapsed, noPeriod) = await LapsedPeriodAsync(id, on, entities, mistakes, logger, traceId, ct).ConfigureAwait(false);
        if (noPeriod is not null)
            return noPeriod;
        return Results.Ok(new ReinstatementPreview(
            lapsed!.Period, lapsed.DueDate is { } due ? IpReinstatementFacts.Text(due) : null, lapsed.StillOpen, lapsed.HasDesignItemRows,
            stored!.Version.ToString(CultureInfo.InvariantCulture)));
    }

    // =====================================================================================
    // The reinstatement
    // =====================================================================================

    /// <summary>
    /// Reinstates lapsed right <paramref name="id"/>: shape, the caller's read, their Write and Append, whether a right can be reinstated here, their rights on the renewal rows, a repeat of a reinstatement already recorded,
    /// the version they saw, the lapse, the move's own rules, their AppendTo on the stage, the renewal history, the lapsed period they were shown, then
    /// the one transaction, then the two raises. The HTTP result (204, or ProblemDetails with a code). Anything not wired fails closed.
    /// </summary>
    /// <param name="mistakes">Reads which periods are stated as closed by mistake: those are not paid.</param>
    /// <param name="bffApplicationIds">The BFF's application ids from the server's configuration, for the check of a record already there
    /// (<see cref="ApplicationDecisionRecord.CheckAsync"/>).</param>
    internal static async Task<IResult> ReinstateAsync(
        Guid id, JsonElement body, IDataverseUserClient user, IGenericEntityService entities, IpBaseDateChange.WriteAccess? access,
        IpClosedByMistakeReader mistakes, ILogger logger, string traceId, CancellationToken ct, TimeProvider? clock = null,
        DecisionRecordWriter? records = null, ConfirmedRaise? confirmed = null,
        Func<Engine.IIpRulesEngineGateway?>? resolveGateway = null, IReadOnlySet<Guid>? bffApplicationIds = null)
    {
        var now = (clock ?? TimeProvider.System).GetUtcNow();
        var (request, problem) = ParseReinstatement(body, now);
        if (request is null)
            return Refuse(id, StatusCodes.Status400BadRequest, IpErrorCodes.ReinstatementInvalid, problem!, logger, traceId);

        var (stored, readFailure) = await IpKeyFieldChange.ReadStoredAsync(
            IpFamilyInvariant.RightTable, id, user, logger, ReinstateTag, traceId, ct, [.. IpBaseDateRule.BaseDateColumns, .. ComparedColumns])
            .ConfigureAwait(false);
        if (readFailure is not null)
            return readFailure;
        var (onRight, notHeld) = await CallerOnRight.CheckRightAsync(id, stored!, access, user, entities, logger, traceId, ct).ConfigureAwait(false);
        if (notHeld is not null)
            return notHeld;
        if (NotAvailableRefusal(id, resolveGateway, logger, traceId) is { } notAvailable)
            return notAvailable;
        if (await RenewalsRefusalAsync(onRight!, access, IpRenewalDecisionWriter.PersonCloseRowColumns, entities, logger, traceId, ct).ConfigureAwait(false) is { } notReadable)
            return notReadable;

        if (records is null)
        {
            logger.LogError("{Tag} {Id}: no Decision Record writer; nothing was changed (traceId={TraceId})", ReinstateTag, id, traceId);
            return CheckFailed("The reinstatement could not be recorded as a Decision, so nothing was changed.", traceId);
        }

        var bffIds = bffApplicationIds ?? new HashSet<Guid>();

        // ── A repeat: the record this same request already wrote, found from the version it sends ─────────────────────────────
        var storedVersion = stored!.Version.ToString(CultureInfo.InvariantCulture);
        var repeat = await RecordedAlreadyAsync(id, request, onRight!.ActingUser, sent: null, blocked: request.RowVersion == storedVersion, entities, records,
            bffIds, logger, traceId, ct).ConfigureAwait(false);
        if (repeat.Refusal is not null)
            return repeat.Refusal;
        if (!repeat.Done)
        {
            if (request.RowVersion != storedVersion)
                return Refuse(id, StatusCodes.Status409Conflict, IpErrorCodes.ChangeConflict, ConflictDetail, logger, traceId);
            if (await WriteReinstatementAsync(onRight, request, user, entities, mistakes, records, bffIds, logger, traceId, now, clock ?? TimeProvider.System, ct)
                .ConfigureAwait(false) is { } notWritten)
            {
                return notWritten;
            }
        }

        // ── After the commit, for the first try and for a repeat: neither raise can change the answer. A repeat on a right that is Closed again
        // raises nothing: the reinstatement it repeats no longer stands. With equal versions the right was read before the first try's commit, so
        // Closed is the state before the reinstatement, not after it: both are raised ───────────────────────────────────────────────
        if (repeat.Done && request.RowVersion != storedVersion && IsClosed(stored))
        {
            logger.LogInformation("{Tag} {Id}: the right is closed again, so the repeat raises nothing (traceId={TraceId})", ReinstateTag, id, traceId);
            return Results.NoContent();
        }

        await Engine.IpCreatingActionRaiser.AfterStageMoveHookAsync(
            confirmed?.ResolveRaiser, id, onRight.ActingUser, user, confirmed?.CallerBearerToken, logger).ConfigureAwait(false);
        await Engine.IpReinstatementRaise.AfterReinstatementAsync(
            resolveGateway, IpReinstateDecisionKey.RecordIdOf(id, request.RowVersion), id, onRight.ActingUser, logger).ConfigureAwait(false);
        return Results.NoContent();
    }

    /// <summary>The checks after a repeat is ruled out, and the write. <c>null</c>: the reinstatement is recorded.</summary>
    private static async Task<IResult?> WriteReinstatementAsync(
        CallerOnRight onRight, Reinstatement request, IDataverseUserClient user, IGenericEntityService entities, IpClosedByMistakeReader mistakes,
        DecisionRecordWriter records, IReadOnlySet<Guid> bffApplicationIds, ILogger logger, string traceId, DateTimeOffset now, TimeProvider clock,
        CancellationToken ct)
    {
        var (id, stored, answers) = (onRight.RightId, onRight.Stored, request.Answers);
        if (await NotLapsedRefusalAsync(id, stored, user, entities, logger, traceId, ct).ConfigureAwait(false) is { } notLapsed)
            return notLapsed;

        // ── The move, by the stage change's own rules: no closed reason, so a closing stage is refused ─────────────────────────
        var (status, moveRefusal) = await ResolveMoveAsync(id, stored, answers.StageId, closedReasonId: null, user, entities, ReinstateTag, logger, traceId, ct)
            .ConfigureAwait(false);
        if (status?.Refusal?.Code == IpErrorCodes.CloseWithoutReason
            || status is { Derived: { } derived, Stage: { } to }
            && (!IpBaseDateRule.IsActive(derived) || string.Equals(to.Code, WillLapseStageCode, StringComparison.OrdinalIgnoreCase)))
        {
            return Refuse(id, StatusCodes.Status400BadRequest, IpErrorCodes.ReinstatementStageNotActive,
                "Choose an active stage: not Planned, not Closed and not Will lapse.", logger, traceId);
        }

        if (moveRefusal is not null)
            return moveRefusal;
        var stage = status!.Stage!;
        if (await BaseDateRefusalAsync(id, stored, user, logger, traceId, ct).ConfigureAwait(false) is { } baseDateRefusal)
            return baseDateRefusal;
        if (await BeforeTheRightRefusalAsync(id, stored, answers.ReinstatedOn, user, logger, traceId, ct).ConfigureAwait(false) is { } beforeTheRight)
            return beforeTheRight;
        var (write, refused) = await CheckedWrite.CheckLookupsAsync(onRight, StatusFields(stage, reason: null, status.Derived!), user, logger, traceId, ct)
            .ConfigureAwait(false);
        if (refused is not null)
            return refused;

        // ── The lapsed period, from the right's renewal history: the one shown, or nothing is written ───────────────────────────
        var (lapsed, noPeriod) = await LapsedPeriodAsync(id, answers.ReinstatedOn, entities, mistakes, logger, traceId, ct).ConfigureAwait(false);
        if (noPeriod is not null)
            return noPeriod;
        if (lapsed!.Period != answers.LapsedPeriod)
        {
            return Refuse(id, StatusCodes.Status409Conflict, IpErrorCodes.ReinstatementPeriodChanged,
                "The lapsed renewal period is not the one you were shown, so nothing was changed. Look again and check it before you reinstate the right.",
                logger, traceId);
        }

        var facts = new IpReinstatementFacts(id, request.RowVersion, IpRenewalDecisionWriter.LapsedClosedReasonCode, stage.Code, answers,
            lapsed.StillOpen, lapsed.HasDesignItemRows);
        return await CommitReinstatementAsync(write!, request, facts, entities, records, bffApplicationIds, logger, traceId, now, clock, ct)
            .ConfigureAwait(false);
    }

    /// <summary>The ONE transaction of a reinstatement: the right's update and its Decision Record, by the writer identity. <c>null</c>: recorded, by this
    /// try or by another try of the same request.</summary>
    private static async Task<IResult?> CommitReinstatementAsync(
        CheckedWrite write, Reinstatement request, IpReinstatementFacts facts, IGenericEntityService entities, DecisionRecordWriter records,
        IReadOnlySet<Guid> bffApplicationIds, ILogger logger, string traceId, DateTimeOffset now, TimeProvider clock, CancellationToken ct)
    {
        var (id, person) = (write.Right.RightId, write.Right.ActingUser);
        IpReinstateDecisionRecord? record = null;
        NonRoutineCloseWallHook();
        try
        {
            record = await records.BuildIpReinstateDecisionAsync(facts, person, now, ct).ConfigureAwait(false);
            // The writer's connection and identity first: without them nothing is sent, so that failure is known to have changed nothing.
            if (!await WriterAnswersAsync(id, records, ReinstateTag, "not reinstated", logger, traceId, ct).ConfigureAwait(false))
                return CheckFailed(NotRecordedDetail, traceId);
            // Never the request's token: the checks are done, and a caller who disconnects stops neither the write nor what follows it.
            await records.CommitIpReinstateAsync(record, BuildCloseUpdate(id, write.RowVersion, write.Fields), CancellationToken.None).ConfigureAwait(false);
            logger.LogInformation("{Tag} {Id}: reinstated to stage {Stage} by {ActingUserId} with Decision Record {RecordId} (traceId={TraceId})",
                ReinstateTag, id, facts.StageCode, person, record.RecordId, traceId);
            return null;
        }
        catch (DecisionRecordRefusedException ex)
        {
            (bool Done, IResult? Refusal)? repeat = null;
            if (ex.Reason is DecisionRecordRefusalReason.IpReinstateAlreadyRecorded or DecisionRecordRefusalReason.IpReinstateRightChanged)
            {
                // Another try of this request may have committed while this one was being checked, or this one itself: the Dataverse client can send the
                // transaction once more. The record answers, as for any repeat. Never the request's token, as for the transaction.
                repeat = await RecordedAlreadyAsync(id, request, person, sent: new RefusedTransaction(record!, ex, clock),
                    blocked: ex.Reason == DecisionRecordRefusalReason.IpReinstateAlreadyRecorded, entities, records, bffApplicationIds, logger, traceId,
                    CancellationToken.None).ConfigureAwait(false);
                if (repeat is { Done: true })
                    return null;
            }

            logger.LogWarning("{Tag} {Id}: the reinstatement is refused or not confirmed: {Reason} (traceId={TraceId})", ReinstateTag, id, ex.Reason, traceId);
            if (repeat is { } notRecorded)
                return notRecorded.Refusal ?? Refuse(id, StatusCodes.Status409Conflict, IpErrorCodes.ChangeConflict, ConflictDetail, logger, traceId);

            // CreateFailed is the transaction that was sent and gave no answer that says it was refused: it may have committed.
            return ex.Reason == DecisionRecordRefusalReason.CreateFailed && !IpKeyFieldChange.TransactionRefused(ex.InnerException)
                ? Refuse(id, StatusCodes.Status500InternalServerError, IpErrorCodes.ReinstatementNotConfirmed,
                    "The reinstatement could not be confirmed, so the right may already be reinstated. Send the same answers again: it is never recorded twice.",
                    logger, traceId)
                : CheckFailed(NotRecordedDetail, traceId);
        }
    }

    private const string NotRecordedDetail = "The reinstatement could not be recorded as a Decision, so nothing was changed.";

    /// <summary>Whether the identity that writes the Decision Record can be reached now. False: nothing was sent.</summary>
    private static async Task<bool> WriterAnswersAsync(
        Guid id, DecisionRecordWriter records, string tag, string notDone, ILogger logger, string traceId, CancellationToken ct)
    {
        try
        {
            await records.WriterUserIdAsync(ct).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogError("{Tag} {Id}: {NotDone}: the Decision Record writer does not answer ({ExceptionType}) (traceId={TraceId})",
                tag, id, notDone, ex.GetType().Name, traceId);
            return false;
        }
    }

    /// <summary>What this request sent, and the refusal it got for it: the record's id is taken, or the right's version moved.</summary>
    private sealed record RefusedTransaction(IpReinstateDecisionRecord Built, DecisionRecordRefusedException Refusal, TimeProvider Clock);

    /// <summary>
    /// Whether the reinstatement of right <paramref name="id"/> at the version the caller sent is already recorded, by the one trust check. Done: the
    /// same person gave the same answers, and the steps after the commit ran for that record, once. A refusal: another person or other answers, a record that could not be read (retryable), or, when
    /// <paramref name="blocked"/> says that no try of this request can have committed or its id is taken, a record that is not this module's own.
    /// Neither: there is no record.
    /// </summary>
    /// <param name="sent">What this request sent and was refused; <c>null</c> before the write. Its refusal is logged here, once the record is read and
    /// before any step (<see cref="DecisionRecordWriter.LogIpReinstateRefusal"/>).</param>
    private static async Task<(bool Done, IResult? Refusal)> RecordedAlreadyAsync(
        Guid id, Reinstatement request, Guid person, RefusedTransaction? sent, bool blocked, IGenericEntityService entities, DecisionRecordWriter records,
        IReadOnlySet<Guid> bffApplicationIds, ILogger logger, string traceId, CancellationToken ct)
    {
        var recordId = IpReinstateDecisionKey.RecordIdOf(id, request.RowVersion);
        var found = sent is null
            ? await IpReinstatementRecord.ReadAsync(entities, records.WriterUserIdAsync, bffApplicationIds, recordId, id, ct).ConfigureAwait(false)
            : await ReadAfterRefusalAsync(entities, records, bffApplicationIds, recordId, id, sent.Clock).ConfigureAwait(false);
        var recorded = found is IpReinstatementTrust.Trusted theirs && theirs.ConfirmedBy == person && theirs.Facts.Answers == request.Answers;
        if (sent is not null)
            records.LogIpReinstateRefusal(recordId, id, sent.Refusal, recorded);

        switch (found)
        {
            case IpReinstatementTrust.Trusted trusted when recorded:
                logger.LogInformation("{Tag} {Id}: this reinstatement is recorded: Decision Record {RecordId} is stored (traceId={TraceId})",
                    ReinstateTag, id, recordId, traceId);
                await records.FinishStoredIpReinstateAsync(trusted, sent?.Built).ConfigureAwait(false);
                return (true, null);
            case IpReinstatementTrust.Trusted:
                return (false, Refuse(id, StatusCodes.Status409Conflict, IpErrorCodes.AlreadyReinstated, AlreadyReinstatedDetail, logger, traceId));
            case IpReinstatementTrust.NotTrusted { Code: IpReinstatementRecord.NotFoundCode }:
                return (false, null);
            case IpReinstatementTrust.NotTrusted notTrusted:
                logger.LogError("{Tag} {Id}: Decision Record {RecordId} is not trusted: {Code} (traceId={TraceId})",
                    ReinstateTag, id, recordId, notTrusted.Code, traceId);
                return (false, blocked
                    ? Refuse(id, StatusCodes.Status500InternalServerError, IpErrorCodes.ReinstatementBlockedByExistingRecord,
                        "An existing Decision Record blocks this reinstatement, so nothing was changed. Ask an administrator to resolve it.", logger, traceId)
                    : Refuse(id, StatusCodes.Status409Conflict, IpErrorCodes.ChangeConflict, ConflictDetail, logger, traceId));
            case var unavailable:
                // Not read, or who wrote or changed it could not be checked now: not used, and a retry may answer.
                if (unavailable is IpReinstatementTrust.Unavailable { LogCode: { } code })
                {
                    logger.LogError("{Tag} {Id}: Decision Record {RecordId} was not checked: {Code} (traceId={TraceId})",
                        ReinstateTag, id, recordId, code, traceId);
                }

                return (false, Refuse(id, StatusCodes.Status503ServiceUnavailable, IpErrorCodes.ReinstatementRecordUnreadable,
                    "Whether this right is already reinstated could not be checked. Try again in a few minutes.", logger, traceId));
        }
    }

    /// <summary>The record's read after a refused transaction: with no request token, and for at most <see cref="IpProcessingJobStore.MaxLandingRead"/>, also
    /// where a call does not end with its token. Not answered by then: <see cref="IpReinstatementTrust.Unavailable"/>. Never throws.</summary>
    private static async Task<IpReinstatementTrust> ReadAfterRefusalAsync(
        IGenericEntityService entities, DecisionRecordWriter records, IReadOnlySet<Guid> bffApplicationIds, Guid recordId, Guid rightId, TimeProvider clock)
    {
        try
        {
            using var time = new CancellationTokenSource(IpProcessingJobStore.MaxLandingRead, clock);
            return await IpReinstatementRecord.ReadAsync(entities, records.WriterUserIdAsync, bffApplicationIds, recordId, rightId, time.Token)
                .WaitAsync(time.Token).ConfigureAwait(false);
        }
        catch (Exception)
        {
            return new IpReinstatementTrust.Unavailable();
        }
    }

    // =====================================================================================
    // The stage route's rule
    // =====================================================================================

    /// <summary>
    /// The stage route, for a right that is Closed as LAPSED: a move to a stage that does not close is always refused (the reinstatement records it),
    /// and another closed reason is refused when the right's renewals show a lapse (<see cref="IpReinstatementRules.ShowsALapse"/>), because the right
    /// did lapse. Another reason is a correction, and allowed, when they show none; the caller's rights on the renewal rows are asked first. The same reason again is no change. A history that cannot be read
    /// refuses, retryable. No refusal: allowed, or the right is not one of those; <c>CorrectsLapsed</c> says that the move is that correction, and
    /// <c>ClosedAs</c> is the code of the stored closed reason, null where there is none. Asked
    /// after the caller's Write and before any write. The refusal says whether the right can be reinstated here.
    /// </summary>
    private static async Task<(string? ClosedAs, bool CorrectsLapsed, IResult? Refusal)> ReinstatementRequiredAsync(
        CallerOnRight onRight, IpBaseDateChange.WriteAccess? access, IpStatusRules.Derived moved, IpStatusRules.IpClosedReason? reason, IDataverseUserClient user,
        IGenericEntityService entities, Func<Engine.IIpRulesEngineGateway?>? resolveGateway, ILogger logger, string traceId, DateTimeOffset now,
        CancellationToken ct)
    {
        var id = onRight.RightId;
        var (closedAs, failure) = await StoredClosedReasonAsync(id, onRight.Stored, user, entities, logger, traceId, ct).ConfigureAwait(false);
        if (failure is not null)
            return (null, false, failure);
        if (closedAs != IpRenewalDecisionWriter.LapsedClosedReasonCode)
            return (closedAs, false, null);

        if (moved.IsClosed)
        {
            if (reason?.Code == closedAs)
                return (closedAs, false, null);
            if (await RenewalsRefusalAsync(onRight, access, HistoryColumns, entities, logger, traceId, ct).ConfigureAwait(false) is { } notReadable)
                return (closedAs, false, notReadable);
            var (history, unreadable) = await RenewalHistoryAsync(id, entities, logger, traceId, ct).ConfigureAwait(false);
            if (unreadable is not null)
                return (closedAs, false, unreadable);
            if (!IpReinstatementRules.ShowsALapse(history!, now.UtcDateTime))
                return (closedAs, true, null);
        }

        return (closedAs, false, Refuse(id, StatusCodes.Status400BadRequest, IpErrorCodes.ReinstatementRequired,
            TakesReinstatement(id, resolveGateway, logger, traceId)
                ? "This right is closed as lapsed, so nothing was changed. Reinstate it first. If it must be closed for another reason, close it again after that."
                : "This right is closed as lapsed, so nothing was changed. " + NotAvailableDetail,
            logger, traceId));
    }

    /// <summary>The one line of a corrected closed reason, after either write of it committed: the right no longer says that it was closed as lapsed.
    /// </summary>
    private static void LogLapsedCorrected(Guid id, IpStatusRules.IpClosedReason reason, Guid actingUser, ILogger logger, string traceId) =>
        logger.LogInformation("[IP-STAGE-CHANGE] {Id}: closed reason corrected from {ReasonBefore} to {ReasonAfter} by {ActingUserId} (traceId={TraceId})",
            id, IpRenewalDecisionWriter.LapsedClosedReasonCode, reason.Code, actingUser, traceId);

    // =====================================================================================
    // Shared reads and answers
    // =====================================================================================

    /// <summary>The refusal of a right that is not closed as lapsed; <c>null</c> when it is.</summary>
    private static async Task<IResult?> NotLapsedRefusalAsync(
        Guid id, IpKeyFieldChange.StoredRow stored, IDataverseUserClient user, IGenericEntityService entities, ILogger logger, string traceId, CancellationToken ct)
    {
        var (closedAs, failure) = await StoredClosedReasonAsync(id, stored, user, entities, logger, traceId, ct).ConfigureAwait(false);
        return failure ?? (closedAs == IpRenewalDecisionWriter.LapsedClosedReasonCode
            ? null
            : Refuse(id, StatusCodes.Status400BadRequest, IpErrorCodes.ReinstatementNotLapsed,
                "Only a right that is closed as lapsed can be reinstated.", logger, traceId));
    }

    /// <summary>Whether the stored right is Closed.</summary>
    private static bool IsClosed(IpKeyFieldChange.StoredRow stored) =>
        stored.Values.TryGetValue(IpStatusRules.LifecycleColumn, out var lifecycle) && lifecycle is IpStatusRules.ClosedLifecycle;

    /// <summary>
    /// The refusal of a date of the office's decision that is before the date the right starts from; <c>null</c>: allowed.
    /// <see cref="IpBaseDateRule.StartDateColumnOf"/> chooses that date from the filing type's creating-action code, read as the caller.
    /// A date the right does not have sets no bound; a code or a date that cannot
    /// be read is 500 <see cref="IpErrorCodes.CheckFailed"/>.
    /// </summary>
    private static async Task<IResult?> BeforeTheRightRefusalAsync(
        Guid id, IpKeyFieldChange.StoredRow stored, DateOnly reinstatedOn, IDataverseUserClient user, ILogger logger, string traceId, CancellationToken ct)
    {
        var (_, code, readFailure) = await CallerCreatingActionCodeAsync(id, stored.Values, user, logger, ReinstateTag, traceId, ct).ConfigureAwait(false);
        if (readFailure is not null)
            return readFailure;

        var column = IpBaseDateRule.StartDateColumnOf(code);
        if (!stored.Row.TryGetProperty(column, out var value) || !TryDate(value, out var starts))
        {
            logger.LogError("{Tag} {Id}: {Column} was not read (traceId={TraceId})", ReinstateTag, id, column, traceId);
            return CheckFailed("A check could not be completed, so nothing was changed.", traceId);
        }

        return reinstatedOn < starts
            ? Refuse(id, StatusCodes.Status400BadRequest, IpErrorCodes.ReinstatementInvalid,
                $"'reinstatedOn' cannot be before the right's {IpBaseDateRule.DateName(column)}.", logger, traceId)
            : null;
    }

    /// <summary>The lapsed period for a decision of the office on <paramref name="reinstatedOn"/>, or the refusal: a renewal history or the statements "closed by
    /// mistake" about it that cannot be read (retryable; never "no statement"), or a date before the due date of the period found. A period without a due date, or none, sets no bound.</summary>
    private static async Task<(IpLapsedPeriod? Lapsed, IResult? Refusal)> LapsedPeriodAsync(
        Guid id, DateOnly reinstatedOn, IGenericEntityService entities, IpClosedByMistakeReader mistakes, ILogger logger, string traceId, CancellationToken ct)
    {
        var (history, unreadable) = await RenewalHistoryAsync(id, entities, logger, traceId, ct).ConfigureAwait(false);
        if (unreadable is not null)
            return (null, unreadable);
        IReadOnlyList<IpClosedByMistake> inForce;
        try
        {
            inForce = await mistakes.ReadInForceAsync([id], ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogError("{Tag} {Id}: the statements about the renewals were not read ({ExceptionType}) (traceId={TraceId})", ReinstateTag, id, ex.GetType().Name, traceId);
            return (null, HistoryNotRead(id, logger, traceId));
        }

        var lapsed = IpReinstatementRules.LapsedPeriod(history!, reinstatedOn, inForce);
        return reinstatedOn < lapsed.DueDate
            ? (null, Refuse(id, StatusCodes.Status400BadRequest, IpErrorCodes.ReinstatementInvalid,
                "'reinstatedOn' cannot be before the due date of the lapsed renewal period.", logger, traceId))
            : (lapsed, null);
    }

    /// <summary>The code of the closed reason the stored right is closed for, read as the caller; <c>null</c> when the right is not Closed, or is Closed
    /// with no reason. A reason that cannot be read is 500 <see cref="IpErrorCodes.CheckFailed"/>.</summary>
    private static async Task<(string? Code, IResult? Failure)> StoredClosedReasonAsync(
        Guid id, IpKeyFieldChange.StoredRow stored, IDataverseUserClient user, IGenericEntityService entities, ILogger logger, string traceId, CancellationToken ct)
    {
        if (!IsClosed(stored)
            || !stored.Values.TryGetValue(IpStatusRules.ClosedReasonColumn, out var reason) || reason is not Guid reasonId)
        {
            return (null, null);
        }

        try
        {
            var read = OwnedChildWrite.CallerDisplayRecords(entities, OwnedChildWrite.CallerRecordDisplay(user)).ToShared();
            if (await IpFilingTypeReader.ReadClosedReasonAsync(read, reasonId, ct).ConfigureAwait(false) is { Value.Code: { } code })
                return (code, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogError("{Tag} {Id}: the stored closed reason was not read ({ExceptionType}) (traceId={TraceId})", ReinstateTag, id, ex.GetType().Name, traceId);
        }

        return (null, CheckFailed("A check could not be completed, so nothing was changed.", traceId));
    }

    /// <summary>
    /// The refusal of a caller without the rights on the right's renewal rows (<see cref="IpRenewalReadRights"/>), asked before anything of a row is used; null
    /// when they hold them. It is the answer for a right that is not found. Rows that cannot be read are the retryable refusal of the history.
    /// </summary>
    /// <param name="columns">Every renewal column that the route uses.</param>
    private static async Task<IResult?> RenewalsRefusalAsync(
        CallerOnRight onRight, IpBaseDateChange.WriteAccess? access, IReadOnlyCollection<string> columns, IGenericEntityService entities, ILogger logger,
        string traceId, CancellationToken ct)
    {
        try
        {
            if (access is not null
                && await new IpRenewalReadRights(onRight.ActingUser, access.Probe, entities, columns, logger, ReinstateTag)
                    .HeldAsync(onRight.RightId, changes: null, ct).ConfigureAwait(false))
            {
                return null;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogError("{Tag} {Id}: the renewal rows were not read ({ExceptionType}) (traceId={TraceId})", ReinstateTag, onRight.RightId, ex.GetType().Name, traceId);
            return HistoryNotRead(onRight.RightId, logger, traceId);
        }

        logger.LogWarning("{Tag} {Id} refused: {Code} (traceId={TraceId})", ReinstateTag, onRight.RightId, IpErrorCodes.RecordNotFound, traceId);
        return IpKeyFieldChange.NotFound(traceId);
    }

    /// <summary>The right's renewal history, read as the application and judged as W3 and the fact document judge it, or the retryable refusal.</summary>
    /// <remarks>One difference, on purpose: no skip limit of an earlier reinstatement is passed. A right can lapse a second time, and this route has to
    /// see every row of that lapse as it is stored.</remarks>
    private static async Task<(IpRenewalJudgedHistory<IpRenewalDecisionRow>.Readable? History, IResult? Refusal)> RenewalHistoryAsync(
        Guid id, IGenericEntityService entities, ILogger logger, string traceId, CancellationToken ct)
    {
        try
        {
            var me = await entities.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
            var rows = (await IpRenewalHistorySource.ReadRowsAsync(entities, [id], HistoryColumns, ct).ConfigureAwait(false))
                .Select(IpRenewalDecisionWriter.RowOf).ToList();
            var creators = await IpRenewalHistorySource.CreatorKindsAsync(entities, rows, me, logger, ct).ConfigureAwait(false);
            var history = IpRenewalHistory.Judge(rows, id, me, creators, skippedThroughPeriod: null);
            IpRenewalHistorySource.LogPersonRowsWithApplication(logger, id, history);
            if (history is IpRenewalJudgedHistory<IpRenewalDecisionRow>.Readable readable)
                return (readable, null);
            IpRenewalHistorySource.LogUnreadable(logger, id, (IpRenewalJudgedHistory<IpRenewalDecisionRow>.Unreadable)history);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogError("{Tag} {Id}: the renewal history was not read ({ExceptionType}) (traceId={TraceId})", ReinstateTag, id, ex.GetType().Name, traceId);
        }

        return (null, HistoryNotRead(id, logger, traceId));
    }

    /// <summary>What a row is judged by, and when it was created: a statement whose record cannot be read is found by it (<see cref="IpClosedByMistakeRules.IsAbout"/>).
    /// </summary>
    private static readonly string[] HistoryColumns = [.. IpRenewalDecisionWriter.RowColumns, IpRenewalDecisionWriter.CreatedOnColumn];

    private static IResult HistoryNotRead(Guid id, ILogger logger, string traceId) =>
        Refuse(id, StatusCodes.Status503ServiceUnavailable, IpErrorCodes.RenewalHistoryUnreadable,
            "The right's renewal history could not be read, so nothing was changed. Try again in a few minutes. If this continues, ask your administrator.",
            logger, traceId);

    private static IResult Refuse(Guid id, int status, string code, string detail, ILogger logger, string traceId)
    {
        logger.LogWarning("{Tag} {Id} refused: {Code} (traceId={TraceId})", ReinstateTag, id, code, traceId);
        return IpKeyFieldChange.Problem(status, code, detail, traceId);
    }

    private static IResult CheckFailed(string detail, string traceId) =>
        IpKeyFieldChange.Problem(StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed, detail, traceId);

    // =====================================================================================
    // What the writer identity's transactions may do to the right (asked by DecisionRecordWriter)
    // =====================================================================================

    /// <summary>Whether an update of a right closes it: the Closed lifecycle and a closed reason, with a stage. Pure.</summary>
    internal static bool Closes(Entity right) =>
        NamesAStage(right) && LifecycleOf(right) == IpStatusRules.ClosedLifecycle
        && right.GetAttributeValue<EntityReference>(IpStatusRules.ClosedReasonColumn) is { } reason && reason.Id != Guid.Empty;

    /// <summary>Whether an update of a right puts it in an active stage: a lifecycle that is neither Planned nor Closed, a stage, and the closed reason
    /// cleared (named, and null). Pure.</summary>
    internal static bool Opens(Entity right) =>
        NamesAStage(right) && LifecycleOf(right) is { } lifecycle && lifecycle is not (IpFilingTypeReader.PlannedLifecycle or IpStatusRules.ClosedLifecycle)
        && right.Attributes.TryGetValue(IpStatusRules.ClosedReasonColumn, out var reason) && reason is null;

    /// <summary>Whether an update of a right leaves it not closed: a lifecycle other than Closed (Planned or an active one), a stage, and the closed reason
    /// cleared. Pure.</summary>
    internal static bool LeavesClosed(Entity right) =>
        NamesAStage(right) && LifecycleOf(right) is { } lifecycle && lifecycle != IpStatusRules.ClosedLifecycle
        && right.Attributes.TryGetValue(IpStatusRules.ClosedReasonColumn, out var reason) && reason is null;

    private static bool NamesAStage(Entity right) =>
        right.GetAttributeValue<EntityReference>(IpClassificationRules.StageColumn) is { } stage && stage.Id != Guid.Empty;

    private static long? LifecycleOf(Entity right) => right.GetAttributeValue<OptionSetValue>(IpStatusRules.LifecycleColumn)?.Value;
}
