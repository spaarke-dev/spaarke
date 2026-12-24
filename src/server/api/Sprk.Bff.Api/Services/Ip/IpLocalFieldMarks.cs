using System.Data;
using System.Text.Json;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Dataverse;
using CallerPatch = Sprk.Bff.Api.Services.Dataverse.InvoiceFamilyLockedWrite.CallerPatch;
using CallerPatchKind = Sprk.Bff.Api.Services.Dataverse.InvoiceFamilyLockedWrite.CallerPatchKind;
using LockedWriteCheck = Sprk.Bff.Api.Services.Dataverse.InvoiceFamilyLockedWrite.LockedWriteCheck;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>
/// The ONE reader and writer of a right's list of local fields (<see cref="IpFieldOwnership.LocalFieldsColumn"/>), always AS THE
/// APPLICATION: a person's edit adds the names it edits (<see cref="AroundPatchAsync"/>), a confirmed family push takes the names it
/// overwrote off (<see cref="RemoveAsync"/>). What the list means is <see cref="IpFieldOwnership"/>'s; this class does the reads and writes.
/// </summary>
/// <remarks>
/// <para><b>Order.</b> The list and the values are two writes, so each path runs them in the order whose failure in between can only leave
/// a field marked local that is not (one extra Confirm later): an edit writes the marks first and then the person's PATCH; a push writes the
/// values first and then removes the names.</para>
/// <para><b>Row version.</b> Every write carries the version its decision was read on; a row changed since is read and decided again, at
/// most <see cref="MaxTries"/> times.</para>
/// <para><b>The person.</b> Before a mark is written for a person's edit they are asked, as themselves, what their own write needs: enabled,
/// an access mode that writes, and Write on the right (<see cref="InvoiceFamilyLockedWrite.PersonStateOf"/>,
/// <see cref="InvoiceFamilyLockedWrite.RightsOfCaller"/>). Only a real column of the right enters the list.</para>
/// <para><b>Logs</b> carry ids, column names and codes only (ADR-015). ADR-010: a static class, no DI registration.</para>
/// <para>Enforced by: <c>IpLocalFieldsWriterGuardTests</c> (ArchTests): the column is named in this class, its rules and the column registry only.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> Existing: <see cref="InvoiceFamilyLockedWrite"/> writes locked columns after
/// the person's own, which is the wrong order for a mark, and its tables and checks are the invoice family's; its person checks are reused.
/// Extension: <see cref="IpFieldOwnership"/> is pure and stays so. Cost of doing nothing: the column cannot be locked, since a person's own
/// write would have to carry it.</para>
/// </remarks>
internal static class IpLocalFieldMarks
{
    /// <summary>How often a write is decided again when the row changed under it.</summary>
    internal const int MaxTries = 3;

    /// <summary>Ids per query of <see cref="ReadListsAsync"/>.</summary>
    private const int IdsPerQuery = 50;

    /// <summary>What an attempt to change the list came to.</summary>
    internal enum Result
    {
        /// <summary>The list already said so; nothing was written.</summary>
        Unchanged,

        /// <summary>The list was written.</summary>
        Written,

        /// <summary>The person may not write the right. Nothing was written.</summary>
        Denied,

        /// <summary>The list would not fit its column (never truncated). Nothing was written.</summary>
        TooLong,

        /// <summary>The right does not exist. Nothing was written.</summary>
        NotFound,

        /// <summary>A read, a check or the write got no answer, or the row kept changing.</summary>
        Unavailable,
    }

    /// <summary>One value a push wrote: its column, the property it is read back through, and whether what is held now is that value.</summary>
    internal sealed record PushedValue(string Column, string ReadProperty, Func<object?, bool> IsStillHeld);

    /// <summary>A person's edit of a right, as the route hands it over.</summary>
    /// <param name="AppOnly">The application's reader and writer; <c>null</c> refuses the edit (<see cref="Result.Unavailable"/>).</param>
    /// <param name="Names">The columns the person's own body names, never a value sent for the list.</param>
    /// <param name="Refusal">The route's answer for a refusal.</param>
    internal sealed record Edit(
        IDataverseUserClient User,
        IFieldMappingDataverseService? AppOnly,
        string EntitySet,
        Guid RightId,
        IReadOnlyCollection<string> Names,
        Func<Result, DataverseUserResponse> Refusal,
        ILogger Logger,
        string? TraceId);

    private sealed record Row(string? List, long Version, IReadOnlyDictionary<string, object?> Values);

    // ── The list, read ────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The stored list of each right in <paramref name="rightIds"/>. A right the read did not return has no entry: the caller must not
    /// take that as "nothing is local". A fault is thrown.
    /// </summary>
    internal static async Task<IReadOnlyDictionary<Guid, string?>> ReadListsAsync(
        IGenericEntityService appOnly, IEnumerable<Guid> rightIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(appOnly);
        var lists = new Dictionary<Guid, string?>();
        foreach (var chunk in rightIds.Distinct().Chunk(IdsPerQuery))
        {
            var query = new QueryExpression(IpFieldOwnership.RightTable)
            {
                ColumnSet = new ColumnSet(IpFieldOwnership.LocalFieldsColumn),
                TopCount = chunk.Length,
            };
            query.Criteria.AddCondition($"{IpFieldOwnership.RightTable}id", ConditionOperator.In, chunk.Cast<object>().ToArray());
            var rows = await appOnly.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
            foreach (var row in rows?.Entities ?? Enumerable.Empty<Microsoft.Xrm.Sdk.Entity>())
                lists[row.Id] = row.GetAttributeValue<string>(IpFieldOwnership.LocalFieldsColumn);
        }

        return lists;
    }

    // ── The list, changed ─────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Adds <paramref name="names"/> to the right's list.</summary>
    internal static Task<(Result Result, string? Fault)> AddAsync(
        IFieldMappingDataverseService appOnly, Guid rightId, IReadOnlyCollection<string> names, CancellationToken ct) =>
        ChangeAsync(
            appOnly, rightId, [],
            row => IpFieldOwnership.TryWithLocal(row.List, names, out var list) ? (true, list) : (false, null),
            ct);

    /// <summary>
    /// Takes off the right's list each name whose column still holds the value the push wrote, on the version that was read. A column
    /// that holds another value was edited since, and stays local. Never cancelled: the values are already written.
    /// </summary>
    internal static Task<(Result Result, string? Fault)> RemoveAsync(
        IFieldMappingDataverseService appOnly, Guid rightId, IReadOnlyCollection<PushedValue> pushed) =>
        ChangeAsync(
            appOnly, rightId, [.. pushed.Select(p => p.ReadProperty)],
            row => (true, IpFieldOwnership.WithoutLocal(
                row.List, pushed.Where(p => p.IsStillHeld(row.Values.GetValueOrDefault(p.ReadProperty))).Select(p => p.Column))),
            CancellationToken.None);

    private static async Task<(Result Result, string? Fault)> ChangeAsync(
        IFieldMappingDataverseService appOnly, Guid rightId, string[] properties, Func<Row, (bool Fits, string? List)> next, CancellationToken ct)
    {
        for (var attempt = 1; attempt <= MaxTries; attempt++)
        {
            try
            {
                if (await ReadAsync(appOnly, rightId, properties, ct).ConfigureAwait(false) is not { } row)
                    return (Result.NotFound, null);

                var (fits, list) = next(row);
                if (!fits)
                    return (Result.TooLong, null);
                if (string.Equals(list, IpFieldOwnership.Format(IpFieldOwnership.Parse(row.List)), StringComparison.Ordinal))
                    return (Result.Unchanged, null);

                await appOnly.UpdateRecordFieldsIfUnchangedAsync(
                        IpFieldOwnership.RightTable, rightId,
                        new Dictionary<string, object?> { [IpFieldOwnership.LocalFieldsColumn] = list }, row.Version, ct)
                    .ConfigureAwait(false);
                return (Result.Written, null);
            }
            catch (DBConcurrencyException)
            {
                // The row changed since it was read: decide again on what it holds now.
            }
            catch (KeyNotFoundException)
            {
                return (Result.NotFound, null);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                return (Result.Unavailable, ex.GetType().Name);
            }
        }

        return (Result.Unavailable, nameof(DBConcurrencyException));
    }

    /// <summary>The right's list, its version and <paramref name="properties"/>; <c>null</c> when it does not exist. A fault is thrown.</summary>
    private static async Task<Row?> ReadAsync(
        IFieldMappingDataverseService appOnly, Guid rightId, string[] properties, CancellationToken ct)
    {
        string[] asked = [IpFieldOwnership.LocalFieldsColumn, InvoiceFamilyLockedWrite.RowVersionColumn, .. properties];
        var row = await appOnly.RetrieveRecordFieldsAsync(IpFieldOwnership.RightTable, rightId, asked, ct).ConfigureAwait(false);
        if (row is null || row.Count == 0)
            return null;

        var version = VersionOf(row.GetValueOrDefault(InvoiceFamilyLockedWrite.RowVersionColumn))
                      ?? throw new InvalidOperationException("The row carries no version.");
        return new Row(row.GetValueOrDefault(IpFieldOwnership.LocalFieldsColumn) as string, version, row);
    }

    /// <summary>The row version as the record read returns it (a whole number arrives as either numeric shape, or as text).</summary>
    private static long? VersionOf(object? value) => value switch
    {
        long l => l,
        int i => i,
        double d when d == Math.Floor(d) => (long)d,
        string s when long.TryParse(s, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var parsed) => parsed,
        _ => null,
    };

    // ── A person's edit ───────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Runs the person's own <paramref name="patch"/> with the marks written before it and checked again after it. Call it where the PATCH is
    /// sent, after every refusal the edit has.
    /// <list type="number">
    /// <item>No name is new: no check and no write; the PATCH goes.</item>
    /// <item>Otherwise only the names that are columns of the right count, the person is asked, and the names are added. A refusal is the
    /// route's answer (<see cref="Edit.Refusal"/>), and nothing is written.</item>
    /// <item>The person's PATCH, without the list. When it is refused they get its answer, and the marks stay.</item>
    /// <item>When it landed, or its outcome is unknown, a name missing by now is put back (a push may have taken it off in between). Not on
    /// the request's token; a failure leaves the edit as it is, with one Warning.</item>
    /// </list>
    /// </summary>
    internal static async Task<CallerPatch> AroundPatchAsync(
        Edit edit, Func<CancellationToken, Task<CallerPatch>> patch, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(edit);
        ArgumentNullException.ThrowIfNull(patch);
        if (edit.AppOnly is not { } appOnly)
            return Refused(edit, Result.Unavailable, "no application writer");

        Row? row;
        try
        {
            row = await ReadAsync(appOnly, edit.RightId, [], ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return Refused(edit, Result.Unavailable, ex.GetType().Name);
        }

        if (row is null)
            return Refused(edit, Result.NotFound, null);

        var names = IpFieldOwnership.Parse(IpFieldOwnership.WithLocal(null, edit.Names));
        var stored = IpFieldOwnership.Parse(row.List);
        var added = names.Where(n => !stored.Contains(n)).ToList();
        var personChecked = false;
        if (added.Count > 0)
        {
            var (columns, failure) = await ColumnsOfTheRightAsync(edit, added, ct).ConfigureAwait(false);
            if (columns is null)
                return failure is not null ? new CallerPatch(CallerPatchKind.ClientFailure, failure) : Refused(edit, Result.Unavailable, "columns");

            names = names.Where(n => stored.Contains(n) || columns.Contains(n)).ToHashSet(StringComparer.Ordinal);
            if (added.Any(columns.Contains))
            {
                var person = await CheckPersonAsync(edit, appOnly, ct).ConfigureAwait(false);
                if (person.Failure is not null)
                    return new CallerPatch(CallerPatchKind.ClientFailure, person.Failure);
                if (person.Refusal is { } refusal)
                    return Refused(edit, refusal, "person");

                var (result, fault) = await AddAsync(appOnly, edit.RightId, names, ct).ConfigureAwait(false);
                if (result is not (Result.Written or Result.Unchanged))
                    return Refused(edit, result, fault);
                personChecked = true;
            }
        }

        if (names.Count == 0)
            return await patch(ct).ConfigureAwait(false);

        CallerPatch written;
        try
        {
            written = await patch(ct).ConfigureAwait(false);
        }
        catch
        {
            await PutBackAsync(edit, appOnly, names, landed: false, personChecked).ConfigureAwait(false);
            throw;
        }

        var landed = written.Kind is CallerPatchKind.Written or CallerPatchKind.PartlySaved;
        if (landed || written.ClientFailure is { } answer && IsNoAnswer(answer))
        {
            await PutBackAsync(edit, appOnly, names, landed, personChecked).ConfigureAwait(false);
        }
        else if (personChecked)
        {
            edit.Logger.LogInformation(
                "[IP-LOCAL-FIELDS] {Table} {RecordId}: the person's update was not saved; its fields stay marked local ({Columns}). TraceId={TraceId}",
                IpFieldOwnership.RightTable, edit.RightId, string.Join(',', names), edit.TraceId);
        }

        return written;
    }

    /// <summary>Step 4 of <see cref="AroundPatchAsync"/>. A person not asked yet is asked first when the PATCH is not known to have landed.</summary>
    private static async Task PutBackAsync(
        Edit edit, IFieldMappingDataverseService appOnly, IReadOnlyCollection<string> names, bool landed, bool personChecked)
    {
        if (!landed && !personChecked)
        {
            var person = await CheckPersonAsync(edit, appOnly, CancellationToken.None).ConfigureAwait(false);
            if (person.Failure is not null || person.Refusal is not null)
            {
                LogNotChecked(edit, names, person.Refusal ?? Result.Unavailable, "person");
                return;
            }
        }

        var (result, fault) = await AddAsync(appOnly, edit.RightId, names, CancellationToken.None).ConfigureAwait(false);
        if (result is not (Result.Written or Result.Unchanged))
            LogNotChecked(edit, names, result, fault);
    }

    private static void LogNotChecked(Edit edit, IEnumerable<string> names, Result result, string? fault) =>
        edit.Logger.LogWarning(
            "[IP-LOCAL-FIELDS] {Table} {RecordId}: the update was sent, but its fields could not be checked as local afterwards ({Columns}): "
            + "{Result} {Fault}. TraceId={TraceId}",
            IpFieldOwnership.RightTable, edit.RightId, string.Join(',', names), result, fault, edit.TraceId);

    private static CallerPatch Refused(Edit edit, Result result, string? fault)
    {
        edit.Logger.LogWarning(
            "[IP-LOCAL-FIELDS] {Table} {RecordId}: the update was refused before it was sent: {Result} {Fault}. TraceId={TraceId}",
            IpFieldOwnership.RightTable, edit.RightId, result, fault, edit.TraceId);
        return new CallerPatch(CallerPatchKind.ClientFailure, edit.Refusal(result));
    }

    /// <summary>
    /// Whether a response says nothing about what Dataverse did: a time-out, a 5xx, a transport fault or an unreadable answer. A 4xx, and a
    /// request that was never sent (no token for the person), is a clear no.
    /// </summary>
    internal static bool IsNoAnswer(DataverseUserResponse response) => response.StatusCode switch
    {
        StatusCodes.Status408RequestTimeout => true,
        >= 400 and < 500 => false,
        0 => response.ErrorCode == DataverseUserClientErrorCodes.ServiceError,
        _ => true,
    };

    /// <summary>
    /// Which of <paramref name="names"/> are columns of the right an update can write, from the table's metadata read AS THE CALLER, like the
    /// route's own. <c>Columns</c> is <c>null</c> when that is not known: <c>Failure</c> is the caller's own error, else there was no answer.
    /// </summary>
    private static async Task<(IReadOnlySet<string>? Columns, DataverseUserResponse? Failure)> ColumnsOfTheRightAsync(
        Edit edit, IReadOnlyCollection<string> names, CancellationToken ct)
    {
        try
        {
            var filter = string.Join(" or ", names.Select(n => $"LogicalName eq '{n}'"));
            var response = await edit.User.GetAsync(
                    $"EntityDefinitions(LogicalName='{IpFieldOwnership.RightTable}')/Attributes?$select=LogicalName,IsValidForUpdate"
                    + $"&$filter={Uri.EscapeDataString(filter)}", ct)
                .ConfigureAwait(false);
            if (!response.IsSuccess)
                return (null, IsNoAnswer(response) ? null : response);
            if (response.Body is not { ValueKind: JsonValueKind.Object } body
                || !body.TryGetProperty("value", out var list) || list.ValueKind != JsonValueKind.Array)
            {
                return (null, null);
            }

            return (list.EnumerateArray()
                .Where(a => a.TryGetProperty("IsValidForUpdate", out var valid) && valid.ValueKind == JsonValueKind.True
                            && a.TryGetProperty("LogicalName", out var name) && name.ValueKind == JsonValueKind.String)
                .Select(a => a.GetProperty("LogicalName").GetString()!.ToLowerInvariant())
                .ToHashSet(StringComparer.Ordinal), null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return (null, null);
        }
    }

    /// <summary>
    /// Whether the person could write the right themselves: enabled, an access mode that writes, and Write on it. Both answers <c>null</c>:
    /// they may. <c>Failure</c> is their own error on who they are.
    /// </summary>
    private static async Task<(Result? Refusal, DataverseUserResponse? Failure)> CheckPersonAsync(
        Edit edit, IFieldMappingDataverseService appOnly, CancellationToken ct)
    {
        try
        {
            var me = await CallerWriteAuthorization.WhoAmIAsync(edit.User, ct).ConfigureAwait(false);
            if (me.Failure is { } failure)
                return IsNoAnswer(failure) ? (Result.Unavailable, null) : (null, failure);

            var state = await InvoiceFamilyLockedWrite.PersonStateOf(appOnly, me.SystemUserId, edit.Logger)(ct).ConfigureAwait(false);
            if (state != LockedWriteCheck.Allowed)
                return (state == LockedWriteCheck.Denied ? Result.Denied : Result.Unavailable, null);

            var rights = await InvoiceFamilyLockedWrite.RightsOfCaller(edit.User, me.SystemUserId)(edit.EntitySet, edit.RightId, ct)
                .ConfigureAwait(false);
            return rights is not { } held
                ? (Result.Unavailable, null)
                : (held.HasFlag(AccessRights.Write) ? null : Result.Denied, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return (Result.Unavailable, null);
        }
    }
}
