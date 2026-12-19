using System.Data;
using System.Globalization;
using System.Text.Json;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.RecordCreation;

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
/// <para><b>The rule.</b> Setting a date (a first date, or a corrected one after the creating Action was raised) is always allowed. Clearing a date
/// of a right that is active (stored lifecycle neither Planned nor Closed, or a stored stage with no readable lifecycle) reads its filing type's
/// creating-Action code AS THE CALLER and decides with <see cref="IpBaseDateRule.Decide"/> on the right as it will be: clearing the date the code
/// needs is 400 <see cref="IpErrorCodes.BaseDateRequired"/>; clearing the other date is allowed; no filing type is 400
/// <see cref="IpErrorCodes.FilingTypeRequired"/>; a code that cannot be read, is empty or names no known date is 500
/// <see cref="IpErrorCodes.CheckFailed"/>. A Planned, Closed or stageless right may have either date cleared.</para>
/// <para><b>Checked as the caller, written as the app.</b> The stored right is read as the caller (<see cref="IpKeyFieldChange.ReadStoredAsync"/>:
/// a row they cannot read is the one 404); Write on the right is asked as the caller (<see cref="CallerRecordAccessProbe"/>, OBO
/// RetrievePrincipalAccess, as the stage change's non-routine close asks it): a denial is 403, an unknown answer 500
/// <see cref="IpErrorCodes.CheckFailed"/>, nothing written. The write is the application's, the two date columns only, conditional on the row
/// version read in this request (<see cref="IGenericEntityService.UpdateIfRowVersionMatchesAsync"/>): a stage change (itself version-conditional)
/// committed in between moves the version, so this change answers 409 <see cref="IpErrorCodes.ChangeConflict"/> and writes nothing, and the
/// reverse holds for the stage change. The two cannot interleave.</para>
/// <para><b>No raise.</b> A changed base date is not sent to the rules engine. Engine re-evaluation on a base-date correction is pending
/// rules-engine-r1's answer.</para>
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
            if (value.ValueKind == JsonValueKind.Null)
            {
                dates[column] = null;
            }
            else if (value.ValueKind == JsonValueKind.String
                     && DateOnly.TryParseExact(value.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            {
                // Dataverse stores no date before 1753-01-01: refused here, by shape, rather than as a failed write.
                if (date < EarliestDataverseDate)
                    return (null, Invalid($"'{property.Name}' must be on or after 1753-01-01."));
                dates[column] = date;
            }
            else
            {
                return (null, Invalid($"'{property.Name}' must be a date as yyyy-MM-dd, or null."));
            }
        }

        return (new Change(dates), null);
    }

    private static IpKeyFieldChange.ShapeRefusal Invalid(string detail) => new(IpErrorCodes.KeyChangeInvalid, detail);

    /// <summary>
    /// Changes right <paramref name="id"/>'s base dates: shape, the caller's read, the caller's Write, the rule on a clear, then one
    /// version-conditional application write. The HTTP result (204, or ProblemDetails with an <c>ip_</c> code).
    /// </summary>
    internal static async Task<IResult> ApplyAsync(
        Guid id, JsonElement body, IDataverseUserClient user, IGenericEntityService entities, WriteAccess? access, ILogger logger, string traceId,
        CancellationToken ct)
    {
        var (change, shapeRefusal) = ParseChange(body);
        if (shapeRefusal is not null)
        {
            return IpKeyFieldChange.Problem(StatusCodes.Status400BadRequest, shapeRefusal.Code, $"Nothing was changed: {shapeRefusal.Detail}", traceId);
        }

        // ── The stored right, as the caller (a row they cannot read and a missing row: one 404) ──────────────────────────
        var (stored, readFailure) = await IpKeyFieldChange.ReadStoredAsync(
            IpFamilyInvariant.RightTable, id, user, traceId, ct, IpBaseDateRule.BaseDateColumns).ConfigureAwait(false);
        if (readFailure is not null)
            return readFailure;

        // ── Write on the right, asked as the caller, before anything is decided or written ───────────────────────────
        if (await CallerWriteRefusalAsync(id, access, logger, traceId, ct).ConfigureAwait(false) is { } denied)
            return denied;

        // ── The rule: only a clear of an active right's date is checked; a set is always allowed ───────────────────────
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

        // ── One write, as the application, the two date columns only, conditional on the version read ──────────────────
        var fields = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var (column, date) in change.Dates)
            fields[column] = date is { } value ? value.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified) : DBNull.Value;

        try
        {
            await entities.UpdateIfRowVersionMatchesAsync(IpFamilyInvariant.RightTable, id,
                stored!.Version.ToString(CultureInfo.InvariantCulture), fields, ct).ConfigureAwait(false);
        }
        catch (DBConcurrencyException)
        {
            logger.LogWarning("{Tag} {Id} refused at the write: {Code} (traceId={TraceId})", Tag, id, IpErrorCodes.ChangeConflict, traceId);
            return IpKeyFieldChange.Problem(StatusCodes.Status409Conflict, IpErrorCodes.ChangeConflict,
                "The record changed while this change was being checked, so nothing was changed. Reload it and try again.", traceId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogError("{Tag} {Id}: the write faulted ({ExceptionType}) (traceId={TraceId})", Tag, id, ex.GetType().Name, traceId);
            return IpKeyFieldChange.Problem(StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed,
                "The change could not be confirmed. Reload the record to see whether it was saved before trying again.", traceId);
        }

        logger.LogInformation("{Tag} {Id}: base date(s) changed: {Columns} (traceId={TraceId})",
            Tag, id, string.Join(",", change.Dates.Keys), traceId);
        return Results.NoContent();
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
    /// Write on the right, asked AS THE CALLER (<see cref="CallerRecordAccessProbe"/>); <c>null</c> when held. A denial is 403 (the caller-failure
    /// shape, <c>record_creation.denied</c>); no probe, no answer or a faulted answer is 500 <see cref="IpErrorCodes.CheckFailed"/>. Nothing written.
    /// </summary>
    private static async Task<IResult?> CallerWriteRefusalAsync(Guid id, WriteAccess? access, ILogger logger, string traceId, CancellationToken ct)
    {
        IReadOnlyList<AccessRights?>? answers = null;
        if (access is not null)
        {
            try
            {
                answers = await access.Probe.GetCallerRightsForRecordsOrUnknownAsync(access.CallerBearerToken, [("sprk_iprights", id)], ct)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                logger.LogWarning("{Tag} {Id}: the caller's access check faulted ({ExceptionType}) (traceId={TraceId})", Tag, id, ex.GetType().Name, traceId);
                answers = null;
            }
        }

        if (answers is not { Count: 1 } || answers[0] is not { } rights)
        {
            logger.LogWarning("{Tag} {Id}: the caller's Write could not be verified; nothing was changed (traceId={TraceId})", Tag, id, traceId);
            return IpKeyFieldChange.Problem(StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed,
                "Your permission to change this record could not be verified, so nothing was changed. Try again in a few minutes.", traceId);
        }

        if (rights.HasFlag(AccessRights.Write))
            return null;

        logger.LogWarning("{Tag} {Id} refused: the caller lacks Write on the right; nothing was changed (traceId={TraceId})", Tag, id, traceId);
        return IpKeyFieldChange.CallerFailure(new DataverseUserResponse
        {
            IsSuccess = false,
            StatusCode = StatusCodes.Status403Forbidden,
            ErrorCode = RecordCreationRefusal.DeniedCode,
        }, traceId);
    }
}
