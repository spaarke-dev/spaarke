using System.Data;
using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip.Engine;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Signals;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>
/// spaarke-ip-module-r1 B4 (owner rule 2026-12-17: an active right has its filing type's base date; uac-r2 option (b)): the ONE operation that
/// changes a right's base dates (<c>sprk_filingdate</c>, <c>sprk_nationalphaseentrydate</c>) after create. Every generic update path refuses them
/// (<see cref="IpBaseDateRule.BaseDateColumns"/> are fixed after create, <c>RecordTableRules.Ip.cs</c>), so a clear of the date an active right
/// needs is refused here, by name, and a correction to another date goes through here.
/// </summary>
/// <remarks>
/// <para><b>Shape</b> (<c>PATCH /api/ip/rights/{id}/base-date</c>): a JSON object naming <c>sprk_filingdate</c> and/or
/// <c>sprk_nationalphaseentrydate</c>, each a date as <c>yyyy-MM-dd</c> or <c>null</c> (cleared). Any other column, a column named twice, an empty
/// body, another value or a date before 1753-01-01 (the earliest Dataverse stores) is 400 <see cref="IpErrorCodes.KeyChangeInvalid"/>.</para>
/// <para><b>The filing date of a right on a phase route</b> (<see cref="Spaarke.Dataverse.Ip.IpInternationalFilingDate"/>), after Write and the stored status and
/// before the rule below. The filing type's route and the right's stored parent are read as the caller. A person who can't open the parent changes
/// no filing date: a body naming it is 400 <see cref="IpErrorCodes.FilingDateFromPct"/>. Otherwise the date is the one
/// recorded on the PCT application, or with none recorded a day before the entry date. A change of the entry date alone is checked against the
/// stored filing date, unless that is the recorded one. A read that faults is 500 <see cref="IpErrorCodes.CheckFailed"/>.</para>
/// <para><b>The filing date of a validation or a unitary patent</b>: the same decision over its European patent. A parent that can't be opened as the
/// caller is 400 <see cref="IpErrorCodes.FilingDateFromEuropean"/>; another date than the recorded one is 400 <see cref="IpErrorCodes.FilingDateNotEuropean"/>;
/// with none recorded, any date is taken. A change of the entry date alone is not asked.</para>
/// <para><b>Another filing date of a PCT application or a European patent</b> (<see cref="IpPctFilingDateCorrection"/>). Its filing type's code is read as the
/// caller. While the setting is off, replacing or clearing a stored date is 503 <see cref="IpErrorCodes.PctFilingDateNotAvailable"/> for every one of them, and
/// the first date of a right that holds none, on the version read, is saved with its change request and answered with 204: nothing is read or written below
/// the right. On: after the write, the rights directly below that take their date from it (the phase rights of a PCT application; the validations and the unitary patent of a European patent) and that
/// the caller can read get the date, and the answer is 200 with those rights and two sentences.</para>
/// <para><b>The rule.</b> Setting a date (a first date, or a corrected one after the creating Action was raised) needs nothing more. Clearing a date
/// of a right that is active (stored lifecycle neither Planned nor Closed; a stage with no readable lifecycle is refused at the read) reads its filing type's
/// creating-Action code AS THE CALLER and decides with <see cref="IpBaseDateRule.Decide"/> on the right as it will be: clearing the date the code
/// needs is 400 <see cref="IpErrorCodes.BaseDateRequired"/>; clearing the other date is allowed; no filing type is 400
/// <see cref="IpErrorCodes.FilingTypeRequired"/>; a code that cannot be read, is empty or names no known date is 500
/// <see cref="IpErrorCodes.CheckFailed"/>. A Planned, Closed or stageless right may have either date cleared.</para>
/// <para><b>Checked as the caller, written as the app.</b> The stored right is read as the caller (<see cref="IpKeyFieldChange.ReadStoredAsync"/>:
/// a row they cannot read is the one 404); Write on the right is asked as the caller (<see cref="CallerRecordAccessProbe"/>, OBO
/// RetrievePrincipalAccess, the probe the stage change asks too): a denial is 403, an unknown answer 500
/// <see cref="IpErrorCodes.CheckFailed"/>, nothing written. The stored stage, lifecycle and closed reason are then compared with the application's
/// read of them (<see cref="IpKeyFieldChange.StoredStatusRefusalAsync"/>), before the rule. The write is the application's: the date columns named and, when one of them changes, the checked caller
/// (<see cref="IpKeyChangePerson"/>), conditional on the row
/// version read in this request (<see cref="IGenericEntityService.UpdateIfRowVersionMatchesAsync"/>): a stage change (itself version-conditional)
/// committed in between moves the version, so this change answers 409 <see cref="IpErrorCodes.ChangeConflict"/> and writes nothing, and the
/// reverse holds for the stage change. The two cannot interleave. A change that is sent with a change request is judged by it after every fault: when the row is there, the change is saved
/// (<see cref="IpProcessingJobStore.EnsureLandedAsync"/>). One that is sent without a request is judged after a refusal by what the right holds then
/// (<see cref="EnsureHeldAsync"/>).</para>
/// <para><b>The creating Action in step (B4 engine base-date sync).</b> The rules engine refuses a creating Action whose <c>sprk_basedate</c>
/// is not the right's date for its code (#4392, <c>base_date_mismatch</c>). So when this change SETS the date the right's filing-type code
/// names (<see cref="IpCreatingActionRaiser.BaseDateColumnOf"/>, read as the caller) and the right has a creating Action, that Action's
/// <c>sprk_basedate</c> is set to the SAME value written to the right, as the application, in ONE <c>ExecuteTransaction</c> with the right's
/// version-conditional update (063's renewal writer pattern): both land or neither does. The Action is found only at 062's deterministic ids
/// (<see cref="IpCreatingActionWriter.ActionIdsOf"/>, both triggers and codes), read as the application by primary key, and updated only when
/// 062's trust check holds (<see cref="IpCreatingActionWriter.IsAppWrittenActionOf"/>: created by the application, not on a user's behalf,
/// regarding this right); when a row is there but none passes, the whole change is 500 <see cref="IpErrorCodes.CheckFailed"/> (Warning
/// <see cref="ActionUntrustedCode"/>), nothing written. The update sets <c>sprk_basedate</c> only
/// (<see cref="IpCreatingActionWriter.BaseDateUpdate"/>). A clear, a change of the other date, a <c>NONE</c> code or
/// a right with no creating Action (e.g. Planned since create) leaves the Action alone, and so does an Action whose own code is not the filing
/// type's current one: the filing type was changed after it, and it runs from the date its own code names. With an Action there, no filing type is 400
/// <see cref="IpErrorCodes.FilingTypeRequired"/> and a code that cannot be read, is empty or names no known date fails closed (500).</para>
/// <para><b>An Action that was created in between</b> (<see cref="LateActionLeftAsync"/>). When no Action was there and the right's date was replaced by another, the
/// Actions are looked for once more after the save: one that runs from the replaced date is moved, while the right holds the date this change saved, in a transaction
/// of its own with a change request of its own. When that does not succeed the answer is 200 with <see cref="IpKeyFieldChange.KeyChangeNotice.ActionOtherDate"/>: the
/// date is saved, and it never says that nothing was changed.</para>
/// <para><b>The stored dates</b> are the application's read of them, after the person's own read of the right, for every comparison, for whether the right holds a
/// filing date, and for the date the change request names as replaced.</para>
/// <para><b>The change request.</b> A change that gives the right another filing date or another entry date, a cleared one included, or that moves the base
/// date of its creating Action while both dates stay, creates one row with every kind that applies (<see cref="IpFactsChangeKind"/>) in
/// <c>sprk_processingjob</c> (<see cref="IpProcessingJobStore.RowForTransaction"/>) in that same transaction, so the right, its Action and the
/// row are stored together or not at all, on every route a right can be on. Without exactly one owner team for the row the change is 503
/// <see cref="IpErrorCodes.ChangeNotAvailable"/>, and a read that faults is 500; nothing is written. Dates sent
/// as they are stored, with an Action that already runs from its date or none, make no row.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> (1) Existing: <see cref="IpStageChange"/>, <see cref="IpKeyFieldChange"/> (typed changes
/// of other fixed columns) and the generic update paths. (2) Extension: the key-field change runs the identity, classification and family checks
/// and the stage change derives a status; a base date needs neither, only the base-date rule on a clear, so it is a third typed operation over
/// the same read and refusal helpers. (3) Cost of doing nothing: with the dates fixed after create no route could set or correct a right's base
/// date, and with them open any generic update could clear the date an active right is docketed from.</para>
/// <para>ADR-010: a static class with its dependencies passed in; no DI registration. ADR-015: identifiers, codes and column names are logged,
/// never a date.</para>
/// </remarks>
internal static class IpBaseDateChange
{
    /// <summary>The parsed change: the dates named, each a date or <c>null</c> (cleared).</summary>
    internal sealed record Change(IReadOnlyDictionary<string, DateOnly?> Dates)
    {
        /// <summary>The columns the change clears.</summary>
        internal IReadOnlyList<string> Cleared => [.. Dates.Where(d => d.Value is null).Select(d => d.Key)];
    }

    /// <summary>What the caller-side Write check needs: the probe and the caller's own bearer token. <c>null</c> (not wired) fails closed.</summary>
    internal sealed record WriteAccess(CallerRecordAccessProbe Probe, string? CallerBearerToken);

    private const string Tag = "[IP-BASE-DATE-CHANGE]";

    /// <summary>A row at a creating-Action id of the right that 062's trust check refuses: the change is refused whole (Warning, ids only).</summary>
    internal const string ActionUntrustedCode = "ip_base_date.action_untrusted";

    /// <summary>The earliest date a Dataverse date column holds; an earlier date is 400 <c>ip_key_change_invalid</c>.</summary>
    internal static readonly DateOnly EarliestDataverseDate = new(1753, 1, 1);

    /// <summary>The change's shape (no I/O): the parsed change, or the refusal. Pure.</summary>
    internal static (Change? Change, IpKeyFieldChange.ShapeRefusal? Refusal) ParseChange(JsonElement body)
    {
        if (body.ValueKind != JsonValueKind.Object || !body.EnumerateObject().Any())
            return (null, Invalid("The change names no base date."));

        var dates = new Dictionary<string, DateOnly?>(StringComparer.Ordinal);
        foreach (var property in body.EnumerateObject())
        {
            var column = property.Name.Trim().ToLowerInvariant();
            if (!IpBaseDateRule.BaseDateColumns.Contains(column))
                return (null, Invalid($"'{property.Name}' is not a column this operation changes."));
            if (dates.ContainsKey(column))
                return (null, Invalid($"'{property.Name}' is named twice."));

            var value = property.Value;
            var (date, refusal) = ParseDate(property);
            if (refusal is not null)
                return (null, refusal);
            dates[column] = date;
        }

        return (new Change(dates), null);
    }

    /// <summary>A named date's value: a date as <c>yyyy-MM-dd</c>, or <c>null</c> (cleared); or the refusal. Pure.</summary>
    internal static (DateOnly? Date, IpKeyFieldChange.ShapeRefusal? Refusal) ParseDate(JsonProperty property)
    {
        var value = property.Value;
        if (value.ValueKind == JsonValueKind.Null)
            return (null, null);
        if (value.ValueKind != JsonValueKind.String
            || !DateOnly.TryParseExact(value.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            return (null, Invalid($"'{property.Name}' must be a date as yyyy-MM-dd, or null."));
        }

        // Dataverse stores no date before 1753-01-01: refused here, by shape, rather than as a failed write.
        return date < EarliestDataverseDate ? (null, Invalid($"'{property.Name}' must be on or after 1753-01-01.")) : (date, null);
    }

    private static IpKeyFieldChange.ShapeRefusal Invalid(string detail) => new(IpErrorCodes.KeyChangeInvalid, detail);

    /// <summary>
    /// Changes right <paramref name="id"/>'s base dates: shape, the caller's read, the caller's Write, the comparison of the stored status
    /// (<see cref="IpKeyFieldChange.StoredStatusRefusalAsync"/>), the filing date of a right that takes it from its parent, the rule on a clear, then one version-conditional application write. The HTTP result: 200 with
    /// <see cref="IpPctFilingDateCorrection.CorrectionAnswer"/> for another filing date of a PCT application or a European patent while the setting is on (a first
    /// date included); 204 for every other change, the first filing date of one while the setting is off among them; or ProblemDetails with an <c>ip_</c>
    /// code (<see cref="IpErrorCodes.SaveNotConfirmed"/> when the outcome of the write is not known).
    /// </summary>
    internal static async Task<IResult> ApplyAsync(
        Guid id, JsonElement body, IDataverseUserClient user, IGenericEntityService entities, IConfiguration configuration, WriteAccess? access,
        ILogger logger, string traceId, CancellationToken ct, TimeProvider? clock = null)
    {
        var (change, shapeRefusal) = ParseChange(body);
        if (shapeRefusal is not null)
        {
            return IpKeyFieldChange.Problem(StatusCodes.Status400BadRequest, shapeRefusal.Code, $"Nothing was changed: {shapeRefusal.Detail}", traceId);
        }

        // ── The stored right, as the caller (a row they cannot read and a missing row: one 404) ──────────────────────────
        var (stored, readFailure) = await IpKeyFieldChange.ReadStoredAsync(
            IpFamilyInvariant.RightTable, id, user, logger, Tag, traceId, ct, IpBaseDateRule.BaseDateColumns).ConfigureAwait(false);
        if (readFailure is not null)
            return readFailure;

        // ── Write on the right, asked as the caller, before anything is decided or written ───────────────────────────
        var (actingUser, denied) = await CallerWriteAsync(id, user, access, logger, traceId, ct).ConfigureAwait(false);
        if (denied is not null)
            return denied;

        // ── The stored status the rule decides on, compared with the application's read of it (DEF-40 (c)). From here on the row holds the two
        // dates as the application reads them ──────────────────────────────────────────────────────────────────────────
        (stored, var unconfirmed) = await IpKeyFieldChange.StoredStatusRefusalAsync(id, stored!, entities, logger, Tag, traceId, ct).ConfigureAwait(false);
        if (unconfirmed is not null)
            return unconfirmed;

        // ── Another filing date of a PCT application or a European patent: behind the setting, except a first date; the same answer for every one of them ──
        var (correction, correctionRefusal) = await DateCorrectionAsync(id, stored!, change!, user, configuration, logger, traceId, ct).ConfigureAwait(false);
        if (correctionRefusal is not null)
            return correctionRefusal;

        // ── The filing date of a right on a phase route comes from its PCT application, that of a part of a European patent from the patent ──
        clock ??= TimeProvider.System;
        var (limit, filingDateRefusal) = await PhaseFilingDateAsync(id, stored!, change!, user, entities, clock, logger, traceId, ct).ConfigureAwait(false);
        if (filingDateRefusal is not null)
            return filingDateRefusal;

        // ── The rule: only a clear of an active right's date is checked; a set needs nothing more ──────────────────────
        var cleared = change!.Cleared;
        if (cleared.Count > 0 && !IpStageChange.StoredIsNotActive(stored!.Values))
        {
            var (verdict, failure) = await IpStageChange.CallerBaseDateVerdictAsync(
                id, stored.Values, column => WillHaveValue(stored.Row, change, column), IpBaseDateRule.Occasion.ClearingBaseDate,
                user, logger, Tag, traceId, ct).ConfigureAwait(false);
            if (failure is not null)
                return failure;

            // The date the code needs is missing on the right as it will be: refused only when THIS change clears it (clearing the other date of
            // a right that already lacks its date is allowed: it does not make the right worse).
            if (verdict!.Kind == IpBaseDateRule.VerdictKind.BaseDateRequired && cleared.Contains(verdict.DateColumn!))
            {
                logger.LogWarning("{Tag} {Id} refused: {Code} (traceId={TraceId})", Tag, id, IpErrorCodes.BaseDateRequired, traceId);
                return IpKeyFieldChange.Problem(StatusCodes.Status400BadRequest, IpErrorCodes.BaseDateRequired,
                    IpBaseDateRule.BaseDateClearRefusedDetail(verdict.DateColumn!), traceId);
            }
        }

        // ── The value each named column will hold: one normalised value, written to the right and (when it is the matching date) the Action ──
        var fields = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var (column, date) in change.Dates)
            fields[column] = date is { } value ? value.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified) : DBNull.Value;

        // ── The creating Action to keep in step (none, or the app-written Action(s) at 062's ids), decided before anything is written ──
        var (actions, syncFailure) = await ActionsToSyncAsync(id, stored!, change, fields, user, entities, logger, traceId, ct).ConfigureAwait(false);
        if (syncFailure is not null)
            return syncFailure;

        // ── Who made the change, in the same write (IpKeyChangePerson); a date sent as it is stored changes nothing and leaves the name ──────
        if (IpKeyChangePerson.Changes(stored!.Row, fields))
            IpKeyChangePerson.Set(fields, actingUser);

        // ── The rights below that take this date and that the caller can read, listed before the date is written ──────────────────────
        IReadOnlyList<Guid> rightsBelow = [];
        if (correction is not null)
        {
            try
            {
                rightsBelow = await IpPctFilingDateCorrection.ReadableRightsBelowAsync(user, entities, id, correction.SourceCode, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                logger.LogWarning("{Tag} {Id}: the rights below could not be read ({ExceptionType}); nothing was changed (traceId={TraceId})",
                    Tag, id, ex.GetType().Name, traceId);
                return IpKeyFieldChange.Problem(StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed,
                    "A check could not be completed, so nothing was changed.", traceId);
            }
        }

        // ── The change request row, for the same transaction (none when both dates and the Action's stay) ────────────────────────────
        var changeId = Guid.NewGuid(); // once per request, before anything is written
        var kinds = ChangedDates(stored.Row, fields, actions.Any(a => a.Moves));
        CreateRequest? changeRow = null;
        if (kinds.Count > 0)
        {
            DateOnly? replaced = null;
            if (kinds.Contains(IpFactsChangeKind.FilingDate) && !IpInternationalFilingDateRule.TryReadStoredDate(stored.Row, IpBaseDateMap.FilingDateColumn, out replaced))
                return IpKeyFieldChange.ChangeNotRecorded(Tag, id, "stored_date_not_read", logger, traceId);
            (changeRow, var notRecorded) = await ChangeRowAsync(Tag, id, changeId, kinds, replaced, actingUser, entities, configuration, logger, traceId, ct)
                .ConfigureAwait(false);
            if (notRecorded is not null)
                return notRecorded;
        }

        // ── One write, as the application: the right's two date columns and that name only, conditional on the version read; with an Action to keep in step
        //    or a change request, the right's update, the Action's sprk_basedate and the row in ONE transaction (all or none) ──────────────────
        // The date to copy is as old as this write: a copy is sent within the same limit as any other use of the date of the right it comes from.
        var copyLimit = WriteTimeLimit.Starting(clock, IpInternationalFilingDateRule.MaxParentAge);
        var rowVersion = stored.Version.ToString(CultureInfo.InvariantCulture);
        try
        {
            using var send = limit?.StartSend(ct);
            var token = send?.Token ?? ct;
            ct.ThrowIfCancellationRequested();
            try
            {
                if (actions.Count == 0 && changeRow is null)
                {
                    await entities.UpdateIfRowVersionMatchesAsync(IpFamilyInvariant.RightTable, id, rowVersion, fields, token).ConfigureAwait(false);
                }
                else
                {
                    List<OrganizationRequest> requests = [RightUpdate(id, rowVersion, fields)];
                    foreach (var (actionId, baseDate, actionVersion, _) in actions)
                        requests.Add(IpCreatingActionWriter.BaseDateUpdate(actionId, baseDate, actionVersion));
                    if (changeRow is not null)
                        requests.Add(changeRow);
                    await entities.ExecuteTransactionAsync(requests, token).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                // Sent, so it can be stored, also when the person is gone.
                if (changeRow is not null)
                    await IpProcessingJobStore.EnsureLandedAsync(ex, changeId, id, entities, clock, logger, Tag, traceId).ConfigureAwait(false);
                else
                    await EnsureHeldAsync(ex, id, fields, actions, entities, clock, logger, traceId).ConfigureAwait(false);
            }
        }
        catch (WriteTooLateException)
        {
            logger.LogWarning("{Tag} {Id}: not written, its parent was read too long ago | Code: {Code} (traceId={TraceId})",
                Tag, id, IpInternationalFilingDateRule.TooLateCode, traceId);
            return IpKeyFieldChange.Problem(StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed,
                "A check could not be completed, so nothing was changed.", traceId);
        }
        catch (Exception ex) when (ex is DBConcurrencyException || SignalWriter.IsConcurrencyVersionMismatch(ex))
        {
            logger.LogWarning("{Tag} {Id} refused at the write: {Code} (traceId={TraceId})", Tag, id, IpErrorCodes.ChangeConflict, traceId);
            return IpKeyFieldChange.Problem(StatusCodes.Status409Conflict, IpErrorCodes.ChangeConflict,
                "The record changed while this change was being checked, so nothing was changed. Reload it and try again.", traceId);
        }
        catch (Exception ex) when (IpKeyFieldChange.TransactionRefused(ex))
        {
            logger.LogError("{Tag} {Id}: the write was refused ({ExceptionType}); nothing was changed (traceId={TraceId})", Tag, id, ex.GetType().Name, traceId);
            return IpKeyFieldChange.Problem(StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed,
                "A check could not be completed, so nothing was changed.", traceId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogError("{Tag} {Id}: the write faulted ({ExceptionType}) (traceId={TraceId})", Tag, id, ex.GetType().Name, traceId);
            return IpKeyFieldChange.Problem(StatusCodes.Status500InternalServerError, IpErrorCodes.SaveNotConfirmed,
                "The change could not be confirmed. Reload the record to see whether it was saved before trying again.", traceId);
        }

        logger.LogInformation("{Tag} {Id}: base date(s) changed: {Columns} | ChangeId: {ChangeId} (traceId={TraceId})",
            Tag, id, string.Join(",", change.Dates.Keys), changeRow?.Target.Id, traceId);

        // ── The date is saved. No Action was there to move with it: one that was created in between, from the replaced date, follows now. The answer stays
        // "saved" whatever comes of it ─────────────────────────────────────────────────────────────────────────────
        IReadOnlyList<IpKeyFieldChange.KeyChangeNotice> late = actions.Count == 0 && await LateActionLeftAsync(
                id, stored, change, actingUser, user, entities, configuration, copyLimit, logger).ConfigureAwait(false)
            ? [IpKeyFieldChange.KeyChangeNotice.ActionOtherDate]
            : [];
        if (correction is null)
            return late.Count == 0 ? Results.NoContent() : Results.Ok(new IpPctFilingDateCorrection.CorrectionAnswer([], late));

        // ── The date is saved: the rights directly below that the caller can read follow it now, the others and the rest with the follow-up ──
        var outcomes = await IpPctFilingDateCorrection.CopyForCallerAsync(user, entities, configuration, rightsBelow,
            correction with { PersonId = actingUser }, copyLimit, clock, logger, ct).ConfigureAwait(false);
        return Results.Ok(new IpPctFilingDateCorrection.CorrectionAnswer(outcomes, [.. IpPctFilingDateCorrection.Notices, .. late]));
    }

    /// <summary>
    /// After a write without a change request was sent and ended in <paramref name="failure"/>. When that is a refusal (<see cref="IpProcessingJobStore.SaysRefused"/>), the
    /// right is read again, as the application, with the time limit of <see cref="IpProcessingJobStore.ChangeLandedAsync"/> and nobody's token: returns when it, and every Action of
    /// the write, holds exactly what the write gives it. Else it throws: <paramref name="failure"/> as it came, or, when they could not be read, a fault without a known outcome.
    /// </summary>
    private static async Task EnsureHeldAsync(
        Exception failure, Guid id, IReadOnlyDictionary<string, object> fields, IReadOnlyList<(Guid ActionId, DateTime BaseDate, string RowVersion, bool Moves)> actions,
        IGenericEntityService entities, TimeProvider clock, ILogger logger, string traceId)
    {
        if (IpProcessingJobStore.SaysRefused(failure))
        {
            bool held;
            try
            {
                using var time = new CancellationTokenSource(IpProcessingJobStore.MaxLandingRead, clock);
                held = await HeldAsync(time.Token).WaitAsync(time.Token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                logger.LogWarning("{Tag} {Id}: whether the change is stored is not known, the right was not read ({ExceptionType}) (traceId={TraceId})", Tag, id, ex.GetType().Name, traceId);
                throw IpProcessingJobStore.NotKnownWhetherStored();
            }

            if (held)
            {
                logger.LogWarning("{Tag} {Id}: the write ended in a fault ({ExceptionType}) and the right holds what it gives | Code: {Code} (traceId={TraceId})",
                    Tag, id, failure.GetType().Name, IpProcessingJobStore.LandedAfterFaultCode, traceId);
                return;
            }
        }

        ExceptionDispatchInfo.Throw(failure);

        async Task<bool> HeldAsync(CancellationToken token)
        {
            var right = await entities.RetrieveAsync(IpFamilyInvariant.RightTable, id, [.. fields.Keys], token).ConfigureAwait(false)
                ?? throw new InvalidOperationException("The right was not answered.");
            if (fields.Any(f => !Equals(right.GetAttributeValue<object>(f.Key), f.Value is DBNull ? null : f.Value)))
                return false;
            if (actions.Count == 0)
                return true;
            var now = await IpCreatingActionWriter.ReadActionsOfAsync(entities, id, token).ConfigureAwait(false);
            return actions.All(a => now.Any(n => n.Id == a.ActionId && IpCreatingActionWriter.BaseDateOf(n) == DateOnly.FromDateTime(a.BaseDate)));
        }
    }

    /// <summary>
    /// After the save: moves the right's creating Action that runs from the date this change replaced (<see cref="IpLateActionMove.MoveLateActionAsync"/>).
    /// True: one is there and could not be moved. A date that was cleared has none to move to: true when one runs from the date it had
    /// (<see cref="IpLateActionMove.LateActionThereAsync"/>). A date that was set for the first time or sent as it is stored has none to look for. It never throws,
    /// and it does not end with the request: the right is saved.
    /// </summary>
    private static async Task<bool> LateActionLeftAsync(
        Guid id, IpKeyFieldChange.StoredRow stored, Change change, Guid person, IDataverseUserClient user, IGenericEntityService entities,
        IConfiguration configuration, WriteTimeLimit limit, ILogger logger)
    {
        if (stored.Values.GetValueOrDefault(IpIdentity.FilingTypeColumn) is not Guid filingType)
            return false;

        var left = false;
        foreach (var (column, value) in change.Dates)
        {
            if (!IpInternationalFilingDateRule.TryReadStoredDate(stored.Row, column, out var held) || held is not { } replaced || replaced == value)
                continue;
            if (value is not { } date)
            {
                left |= await IpLateActionMove.LateActionThereAsync(
                    IpInternationalFilingDateRule.CallerReads(user), entities, id, filingType, column, replaced, logger).ConfigureAwait(false);
            }
            else
            {
                left |= await IpLateActionMove.MoveLateActionAsync(IpInternationalFilingDateRule.CallerReads(user), entities, configuration,
                    new IpSavedDate(id, filingType, column, replaced, date, person), limit, logger, CancellationToken.None).ConfigureAwait(false) is not null;
            }
        }

        return left;
    }

    /// <summary>
    /// The date to copy when the change gives a PCT application or a European patent another filing date (its person is set by the caller), or the refusal of
    /// that change: the setting is off and a stored date would be replaced or cleared, or the filing type or the stored date could not be read. Neither for any
    /// other change, and none for a first date while the setting is off: its change request waits for the follow-up. The filing type is read as the caller.
    /// </summary>
    private static async Task<(IpDateToCopy? Copy, IResult? Refusal)> DateCorrectionAsync(
        Guid id, IpKeyFieldChange.StoredRow stored, Change change, IDataverseUserClient user, IConfiguration configuration, ILogger logger, string traceId,
        CancellationToken ct)
    {
        if (!change.Dates.TryGetValue(IpBaseDateMap.FilingDateColumn, out var date))
            return (null, null);
        var readable = IpInternationalFilingDateRule.TryReadStoredDate(stored.Row, IpBaseDateMap.FilingDateColumn, out var replaced);
        if (readable && replaced == date)
            return (null, null);

        (bool Read, string? Code) source = default;
        try
        {
            source = await IpPctFilingDateCorrection.SourceCodeAsync(IpInternationalFilingDateRule.CallerReads(user),
                stored.Values.GetValueOrDefault(IpIdentity.FilingTypeColumn) as Guid?, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning("{Tag} {Id}: the filing type could not be read ({ExceptionType}); nothing was changed (traceId={TraceId})",
                Tag, id, ex.GetType().Name, traceId);
        }

        if (source is { Read: true, Code: null })
            return (null, null);
        if (source.Code is not { } sourceCode || !readable)
        {
            return (null, IpKeyFieldChange.Problem(StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed,
                "A check could not be completed, so nothing was changed.", traceId));
        }

        if (!IpPctFilingDateCorrection.IsOn(configuration))
            return (null, IpPctFilingDateCorrection.IsFirstDate(replaced, date) ? null : IpPctFilingDateCorrection.NotAvailable(Tag, id, logger, traceId));
        return (new IpDateToCopy(id, sourceCode, date, replaced, Guid.Empty), null);
    }

    /// <summary>What the change request is about: the dates that get another value than <paramref name="storedRow"/> holds, or the Action's alone
    /// (<paramref name="actionMoves"/>). Empty: no request is made.</summary>
    private static List<IpFactsChangeKind> ChangedDates(JsonElement storedRow, IReadOnlyDictionary<string, object> fields, bool actionMoves)
    {
        bool Changes(string column) => IpKeyChangePerson.Changes(storedRow, fields.Where(f => f.Key == column).ToDictionary());
        var kinds = new List<IpFactsChangeKind>();
        if (Changes(IpBaseDateMap.FilingDateColumn))
            kinds.Add(IpFactsChangeKind.FilingDate);
        if (Changes(IpBaseDateMap.NationalPhaseEntryDateColumn))
            kinds.Add(IpFactsChangeKind.EntryDate);
        if (kinds.Count == 0 && actionMoves)
            kinds.Add(IpFactsChangeKind.ActionDate);
        return kinds;
    }

    /// <summary>The create of the change request row (<see cref="IpProcessingJobStore.RowForTransaction"/>) for the transaction of the change it is about: this
    /// route's, a key-field change's with another filing date, and a late move of an Action; or why it can't be made. Writes nothing.</summary>
    internal static async Task<(CreateRequest? Row, IResult? Refusal)> ChangeRowAsync(
        string logTag, Guid id, Guid changeId, IReadOnlyList<IpFactsChangeKind> kinds, DateOnly? replaced, Guid person, IGenericEntityService entities,
        IConfiguration configuration, ILogger logger, string traceId, CancellationToken ct)
    {
        try
        {
            var content = new IpFactsChange(id, kinds, person, replaced).ToContent();
            var (teamId, refusal) = await SecureChildShareSynchronizer.ResolveSecureOwnerTeamAsync(entities, configuration, ct).ConfigureAwait(false);
            if (teamId is not { } ownerTeam)
                return (null, IpKeyFieldChange.ChangeNotRecorded(logTag, id, IpProcessingJobStore.NoTeamCode(refusal), logger, traceId));
            return (IpProcessingJobStore.RowForTransaction(changeId, content, ownerTeam), null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return (null, IpKeyFieldChange.ChangeNotRecorded(logTag, id, ex.GetType().Name, logger, traceId));
        }
    }

    /// <summary>
    /// The filing date rule on the right as it will be (<see cref="IpInternationalFilingDate"/>); no refusal = allowed, or the date is the
    /// right's own. The route and the stored parent are read as the caller; of a parent they opened without a date the application is asked whether one is
    /// stored (<see cref="IpInternationalFilingDateRule.ParentAsync"/>). A right that takes its date from a parent is written within the limit that starts before the
    /// parent is read.
    /// </summary>
    private static async Task<(WriteTimeLimit? Limit, IResult? Refusal)> PhaseFilingDateAsync(
        Guid id, IpKeyFieldChange.StoredRow stored, Change change, IDataverseUserClient user, IGenericEntityService entities, TimeProvider clock, ILogger logger,
        string traceId, CancellationToken ct)
    {
        WriteTimeLimit? limit = null;
        IResult CheckFailed() => IpKeyFieldChange.Problem(StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed,
            "A check could not be completed, so nothing was changed.", traceId);

        var named = change.Dates.ContainsKey(IpBaseDateMap.FilingDateColumn);
        IpFilingDateOrigin? origin;
        IpPctParent? parent;
        try
        {
            var read = IpInternationalFilingDateRule.CallerReads(user);
            origin = await IpInternationalFilingDateRule.OriginAsync(
                read, stored.Values.GetValueOrDefault(IpIdentity.FilingTypeColumn) as Guid?, ct).ConfigureAwait(false);
            // The entry date is not compared with the date of a European patent.
            if (origin == IpFilingDateOrigin.Own || (origin == IpFilingDateOrigin.EuropeanPatent && !named))
                return (null, null);
            var parentId = stored.Values.GetValueOrDefault(IpClassificationRules.ParentColumn) as Guid?;
            if (parentId is not null)
                limit = WriteTimeLimit.Starting(clock, IpInternationalFilingDateRule.MaxParentAge);
            parent = origin is { } known
                ? await IpInternationalFilingDateRule.ParentAsync(
                    read, IpInternationalFilingDateRule.ApplicationReads(entities), IpInternationalFilingDateRule.StoredTypeReads(entities), known, parentId, ct).ConfigureAwait(false)
                : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning("{Tag} {Id}: the filing type or the parent could not be read ({ExceptionType}); nothing was changed (traceId={TraceId})",
                Tag, id, ex.GetType().Name, traceId);
            return (null, CheckFailed());
        }

        if (origin is not { } from || parent is null
            || !WillHold(stored.Row, change, IpBaseDateMap.FilingDateColumn, out var filingDate)
            || !WillHold(stored.Row, change, IpBaseDateMap.NationalPhaseEntryDateColumn, out var entryDate))
        {
            logger.LogWarning("{Tag} {Id}: the filing date could not be checked; nothing was changed (traceId={TraceId})", Tag, id, traceId);
            return (null, CheckFailed());
        }

        IpFilingDateDecision decision;
        if (named)
            decision = IpInternationalFilingDate.Decide(from, parent, namesFilingDate: true, filingDate, entryDate);
        else
            decision = parent.RecordedDate(from) is { } recorded && recorded == filingDate
                ? IpFilingDateDecision.Admit
                : IpInternationalFilingDate.AgainstEntry(filingDate, entryDate);

        var (code, detail) = decision.Kind switch
        {
            IpFilingDateDecisionKind.Admit => (null, null),
            IpFilingDateDecisionKind.ParentUnreadable => IpInternationalFilingDateRule.CantOpen(from),
            _ => (decision.Code, $"{IpInternationalFilingDate.Detail(decision.Code!)} Nothing was changed."),
        };
        if (code is null)
            return (limit, null);

        logger.LogWarning("{Tag} {Id} refused: {Code} (traceId={TraceId})", Tag, id, code, traceId);
        return (null, IpKeyFieldChange.Problem(StatusCodes.Status400BadRequest, code, detail!, traceId));
    }

    /// <summary>The date <paramref name="column"/> holds on the right as it will be; <c>false</c> when the stored value is not a date.</summary>
    private static bool WillHold(JsonElement storedRow, Change change, string column, out DateOnly? date) =>
        change.Dates.TryGetValue(column, out date) || IpInternationalFilingDateRule.TryReadStoredDate(storedRow, column, out date);

    /// <summary>The right's update inside the transaction: the named date columns and who changed them (a cleared one null), conditional on <paramref name="rowVersion"/>.</summary>
    private static UpdateRequest RightUpdate(Guid id, string rowVersion, IReadOnlyDictionary<string, object> fields)
    {
        var right = new Entity(IpFamilyInvariant.RightTable, id) { RowVersion = rowVersion };
        foreach (var (column, value) in fields)
            right[column] = value is DBNull ? null : value;
        return new UpdateRequest { Target = right, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches };
    }

    /// <summary>
    /// The creating Action(s) whose <c>sprk_basedate</c> this change must set, each with the value written to the right and whether it runs from another
    /// date today; or the refusal. Empty
    /// when the change sets no date, the right has no row at any of 062's ids, its code is <c>NONE</c>, the change does not set the date the code
    /// names, or the right's Action has another code than its filing type's. A row there that is not the application's Action for this right (062's trust check) refuses the whole change.
    /// </summary>
    private static async Task<(IReadOnlyList<(Guid ActionId, DateTime BaseDate, string RowVersion, bool Moves)> Actions, IResult? Failure)> ActionsToSyncAsync(
        Guid id, IpKeyFieldChange.StoredRow stored, Change change, IReadOnlyDictionary<string, object> fields, IDataverseUserClient user,
        IGenericEntityService entities, ILogger logger, string traceId, CancellationToken ct)
    {
        IResult CheckFailed() => IpKeyFieldChange.Problem(StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed,
            "A check could not be completed, so nothing was changed.", traceId);

        // Only a set can move the Action's base date (a clear leaves the Action alone).
        if (!change.Dates.Values.Any(date => date is not null))
            return ([], null);

        // The right's creating Action, at 062's deterministic ids only, read as the application by primary key.
        IReadOnlyList<Entity> held;
        try
        {
            held = await IpCreatingActionWriter.ReadActionsOfAsync(entities, id, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning("{Tag} {Id}: the creating action could not be read ({ExceptionType}); nothing was changed (traceId={TraceId})",
                Tag, id, ex.GetType().Name, traceId);
            return ([], CheckFailed());
        }

        if (held.Count == 0)
            return ([], null);

        // Which date the Action runs from: the right's filing-type code, read as the caller (the rule's read). An Action is there, so a code that
        // cannot be decided fails closed: the Action could be left on a date the right no longer has.
        var (noFilingType, code, readFailure) = await IpStageChange.CallerCreatingActionCodeAsync(
            id, stored.Values, user, logger, Tag, traceId, ct).ConfigureAwait(false);
        if (readFailure is not null)
            return ([], readFailure);
        if (code is not null && string.Equals(code.Trim(), IpCreatingActionRaiser.NoActionSentinel, StringComparison.Ordinal))
            return ([], null);
        // No filing type is a state the user can fix: 400, as the route answers it elsewhere (uac-r2). A null or unknown code stays 500.
        if (noFilingType)
        {
            logger.LogWarning("{Tag} {Id} refused: {Code} (traceId={TraceId})", Tag, id, IpErrorCodes.FilingTypeRequired, traceId);
            return ([], IpKeyFieldChange.Problem(StatusCodes.Status400BadRequest, IpErrorCodes.FilingTypeRequired,
                IpBaseDateRule.FilingTypeRequiredDetail(IpBaseDateRule.Occasion.SettingRaisedBaseDate), traceId));
        }

        if (IpCreatingActionRaiser.BaseDateColumnOf(code) is not { } column)
        {
            logger.LogWarning("{Tag} {Id}: the creating action's date could not be decided; nothing was changed | Code: {Code} (traceId={TraceId})",
                Tag, id, string.IsNullOrWhiteSpace(code) ? IpCreatingActionRaiser.NoCodeCode : IpCreatingActionRaiser.UnknownCodeCode, traceId);
            return ([], CheckFailed());
        }

        // The change does not set the matching date: the Action's base date is unchanged.
        if (!fields.TryGetValue(column, out var value) || value is not DateTime baseDate)
            return ([], null);

        // 062's trust check: only the application's own Action for this right is updated; any other row at the ids refuses the change.
        Guid me;
        try
        {
            me = await entities.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning("{Tag} {Id}: the application identity could not be read ({ExceptionType}); nothing was changed (traceId={TraceId})",
                Tag, id, ex.GetType().Name, traceId);
            return ([], CheckFailed());
        }

        var trusted = held.Where(h => IpCreatingActionWriter.IsAppWrittenActionOf(h, id, me)).ToList();
        var untrusted = held.Except(trusted).ToList();
        if (trusted.Count == 0)
        {
            logger.LogWarning("{Tag} {Id}: a row at the creating action id is not the application's action for this right; nothing was changed | ActionId: {ActionId} | Code: {Code} (traceId={TraceId})",
                Tag, id, string.Join(",", held.Select(h => h.Id)), ActionUntrustedCode, traceId);
            return ([], CheckFailed());
        }

        // uac-r2: a foreign row at another id is skipped (the writer skips it too) but made visible.
        if (untrusted.Count > 0)
        {
            logger.LogWarning("{Tag} {Id}: a row at a creating action id is not the application's action for this right; left untouched | ActionId: {ActionId} | Code: {Code} (traceId={TraceId})",
                Tag, id, string.Join(",", untrusted.Select(h => h.Id)), ActionUntrustedCode, traceId);
        }

        // An Action moves only by the date its OWN code names. One of another code belongs to an earlier filing type and keeps its date.
        // The Action's update is conditional on the version read here (uac-r2): a row changed since rolls the transaction back (409).
        var actions = new List<(Guid ActionId, DateTime BaseDate, string RowVersion, bool Moves)>();
        foreach (var row in trusted.Where(h => string.Equals(IpCreatingActionWriter.CodeOf(h), code!.Trim(), StringComparison.Ordinal)))
        {
            var actionId = row.Id;
            if (IpCreatingActionWriter.VersionOf(row) is not { } actionVersion)
            {
                logger.LogWarning("{Tag} {Id}: the creating action's row version could not be read; nothing was changed | ActionId: {ActionId} (traceId={TraceId})",
                    Tag, id, actionId, traceId);
                return ([], CheckFailed());
            }

            actions.Add((actionId, baseDate, actionVersion, IpCreatingActionWriter.BaseDateOf(row) != DateOnly.FromDateTime(baseDate)));
        }

        return (actions, null);
    }

    /// <summary>Whether <paramref name="column"/> has a value on the right as it will be: the change's value when it names it, else the stored one.</summary>
    private static bool WillHaveValue(JsonElement storedRow, Change change, string column)
    {
        if (change.Dates.TryGetValue(column, out var date))
            return date is not null;
        return storedRow.TryGetProperty(column, out var value)
               && value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)
               && !(value.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(value.GetString()));
    }

    /// <summary>
    /// Who the caller is (<c>WhoAmI</c> under their own token) and their Write on the right, asked AS THE CALLER
    /// (<see cref="CallerRecordAccessProbe"/>): their <c>systemuserid</c> when both are held. A denial is 403 (the caller-failure
    /// shape, <c>record_creation.denied</c>); no person, no probe, no answer or a faulted answer is 500 <see cref="IpErrorCodes.CheckFailed"/>.
    /// Nothing written.
    /// </summary>
    private static async Task<(Guid ActingUser, IResult? Refusal)> CallerWriteAsync(
        Guid id, IDataverseUserClient user, WriteAccess? access, ILogger logger, string traceId, CancellationToken ct)
    {
        IReadOnlyList<AccessRights?>? answers = null;
        var actingUser = Guid.Empty;
        if (access is not null)
        {
            try
            {
                var me = await CallerWriteAuthorization.WhoAmIAsync(new IpCallerQuestions(user), ct).ConfigureAwait(false);
                actingUser = me.Failure is null ? me.SystemUserId : Guid.Empty;
                answers = await access.Probe.GetCallerRightsForRecordsOrUnknownAsync(access.CallerBearerToken, [("sprk_iprights", id)], ct)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                logger.LogWarning("{Tag} {Id}: the caller's access check faulted ({ExceptionType}) (traceId={TraceId})", Tag, id, ex.GetType().Name, traceId);
                answers = null;
            }
        }

        if (actingUser == Guid.Empty || answers is not { Count: 1 } || answers[0] is not { } rights)
        {
            logger.LogWarning("{Tag} {Id}: the caller or their Write could not be verified; nothing was changed (traceId={TraceId})", Tag, id, traceId);
            return (Guid.Empty, IpKeyFieldChange.Problem(StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed,
                "Your permission to change this record could not be verified, so nothing was changed. Try again in a few minutes.", traceId));
        }

        if (rights.HasFlag(AccessRights.Write))
            return (actingUser, null);

        logger.LogWarning("{Tag} {Id} refused: the caller lacks Write on the right; nothing was changed (traceId={TraceId})", Tag, id, traceId);
        return (Guid.Empty, IpKeyFieldChange.CallerFailure(new DataverseUserResponse
        {
            IsSuccess = false,
            StatusCode = StatusCodes.Status403Forbidden,
            ErrorCode = RecordCreationRefusal.DeniedCode,
        }, traceId));
    }
}
