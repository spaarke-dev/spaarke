using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.FieldMappings.Dtos;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip;

namespace Sprk.Bff.Api.Api.FieldMappings;

/// <summary>
/// spaarke-ip-module-r1 task 035 (FR-13, FR-20): how a family push treats the fields of a right that were edited on the right itself
/// (local). The decision is <see cref="IpFieldOwnership.DecidePush"/>, the one owner; this class is the push's side of it: it reads the
/// right's current values AS THE CALLER and its list as the application, builds the candidates from the payload the push would write, and
/// turns the decision into the columns to drop from that payload, the Confirm items to return and the names to take off the list after it.
/// </summary>
/// <remarks>
/// <para><b>Never silent.</b> A local field is kept unless the person confirmed it: the confirmation names the record, the column and
/// the <see cref="PushConfirmItem.Token"/> of the item they were shown, which hashes the old and the new value, so a value that changed
/// since the preview is asked about again (a stale-confirm guard, not an authorization: see <see cref="TokenFor"/>). A confirmed field leaves the list only after its value landed
/// (<see cref="ReleaseConfirmedAsync"/>), so a failure in between costs one more Confirm and never an overwrite nobody was asked about.</para>
/// <para><b>Additive.</b> Only a table that tracks local fields (<see cref="IpFieldOwnership.TracksLocalFields"/>, the right) is touched;
/// every other consumer of the push (matter, project, event, document) runs exactly as before, and the new request and response members
/// are optional.</para>
/// <para><b>Who reads and writes (ADR-002; wave rule).</b> The values are read through the caller's impersonated query and written by the push's
/// own write as the caller, which never holds the list. The list is the application's (<see cref="IpLocalFieldMarks"/>): it is read only for a
/// right the caller's own read returned. Ids and column names only are logged, never a value (ADR-015).</para>
/// </remarks>
internal static class FieldMappingPushLocalFields
{
    /// <summary>The fixed text of a child whose list of local fields could not be read. Names no record and no value.</summary>
    internal const string UnreadableMessage = "Not written: the record could not be checked for fields edited on it, so it was left unchanged.";

    /// <summary>The fixed text on a result for a field kept because it was edited on the record.</summary>
    internal const string KeptLocalMessage = "Kept: this field was edited on this record; confirm to overwrite it with the family's value.";

    private const string BindSuffix = "@odata.bind";

    /// <summary>The column a payload key writes: a bind key without its suffix, lower case.</summary>
    internal static string ColumnOfKey(string key) =>
        (key.EndsWith(BindSuffix, StringComparison.Ordinal) ? key[..^BindSuffix.Length] : key).ToLowerInvariant();

    internal static bool IsBind(string key) => key.EndsWith(BindSuffix, StringComparison.Ordinal);

    /// <summary>
    /// The confirmation token of one value: it binds record, column, the value the field holds now and the value the push would write
    /// (as the same two texts the preview and the apply both compute). Opaque to the client.
    /// </summary>
    /// <remarks>
    /// <b>What the token is, and is not (uac-r2 review of task 035).</b> It is an UNKEYED hash (SHA-256, no secret) of the record, the
    /// column and the old and new values, so anyone who knows those four can compute it; it is not a signature and not a credential.
    /// It grants nothing: a confirmed overwrite is written as the CALLER (the push's own write), so Dataverse still checks the caller's
    /// Write on the record and the column, and the person could write the value without a token. Its one job is to be a STALE-CONFIRM
    /// guard: a confirmation counts only while the field still holds the old value shown and the family still gives the new value
    /// shown, so a value that changed since the preview is asked about again. Do not rely on it for authorization, and do not add a
    /// secret to it: nothing here is a trust boundary.
    /// </remarks>
    internal static string TokenFor(Guid recordId, string column, Dictionary<string, JsonElement>? row, bool isLookup, object? wire)
    {
        var current = string.Empty;
        if (row is not null
            && row.TryGetValue(isLookup ? FieldMappingPushLookups.LookupValueProperty(column) : column, out var value)
            && value.ValueKind != JsonValueKind.Null)
        {
            current = value.ValueKind == JsonValueKind.String ? value.GetString() ?? string.Empty : value.GetRawText();
        }

        var next = isLookup
            ? FieldMappingPushFamily.LookupIdOf(wire as string)?.ToString("D") ?? string.Empty
            : FieldMappingPushFamily.TextOf(wire);
        var text = $"{recordId:D}\n{column.ToLowerInvariant()}\n{current}\n{next}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..24];
    }

    // ── The preview: the same decision, nothing written ──────────────────────────────────────────────────────────────

    /// <summary>One value the preview computed for a child: the column, what it holds, what the family would write, and its token.</summary>
    internal sealed record PreviewValue(string Column, string? Old, string? New, bool Same, string Token);

    /// <summary>
    /// Splits one child's would-be changes into the ones a push writes and the Confirm items (<see cref="IpFieldOwnership.DecidePush"/>
    /// with nothing confirmed). <paramref name="changes"/> is edited in place: a local field's change is removed from it.
    /// </summary>
    /// <param name="storedList">The right's list, read as the application (<see cref="IpLocalFieldMarks.ReadListsAsync"/>).</param>
    internal static List<PushConfirmItem> SplitPreview(
        Guid recordId, string? name, string? storedList, IReadOnlyList<PreviewValue> values, List<PushPreviewChange> changes)
    {
        var decision = IpFieldOwnership.DecidePush(
            storedList, null, values.Select(v => new IpFieldOwnership.Candidate(v.Column, v.Old, v.New, v.Same)));
        var kept = decision.Confirm.Select(c => c.Column).ToHashSet(StringComparer.OrdinalIgnoreCase);
        changes.RemoveAll(c => kept.Contains(c.Column));
        return
        [
            .. decision.Confirm.Select(c => new PushConfirmItem
            {
                RecordId = recordId,
                Name = name,
                Column = c.Column,
                Old = c.Old,
                New = c.New,
                Token = values.First(v => string.Equals(v.Column, c.Column, StringComparison.OrdinalIgnoreCase)).Token,
            }),
        ];
    }

    // ── The apply ────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>What the apply does about local fields for one child.</summary>
    /// <param name="Failure">Not <c>null</c>: the child could not be checked and is not written (fail closed); the fixed text.</param>
    /// <param name="DroppedKeys">Payload keys not to write: local fields the person did not confirm.</param>
    /// <param name="Confirm">The Confirm items for what was kept.</param>
    /// <param name="Confirmed">The local columns the person confirmed: they leave the list once their value landed.</param>
    internal sealed record Gate(
        string? Failure, IReadOnlyList<string> DroppedKeys, IReadOnlyList<PushConfirmItem> Confirm, IReadOnlyList<string> Confirmed)
    {
        internal static Gate Failed { get; } = new(UnreadableMessage, [], [], []);
    }

    /// <summary>
    /// Decides one child's payload: reads the current value of every column in <paramref name="payload"/> as the caller, then the list of the
    /// row that read returned as the application, then asks <see cref="IpFieldOwnership.DecidePush"/>. With no reader, an unreadable child or
    /// a failed read the answer is <see cref="Gate.Failed"/>: the child is not written (a push never overwrites what it could not check).
    /// </summary>
    internal static async Task<Gate> GateAsync(
        IImpersonatedCommunicationQuery? query,
        IGenericEntityService? entities,
        string targetEntity,
        Guid childId,
        IReadOnlyDictionary<string, object?> payload,
        IReadOnlyCollection<PushConfirmedOverwrite>? confirmed,
        Guid callerSystemUserId,
        CancellationToken ct,
        Microsoft.Extensions.Logging.ILogger? logger = null)
    {
        if (query is null || entities is null)
            return Gate.Failed;

        Dictionary<string, JsonElement>? row;
        string? storedList;
        try
        {
            var idColumn = $"{targetEntity}id";
            var set = await entities.GetEntitySetNameAsync(targetEntity, ct).ConfigureAwait(false);
            var columns = new List<string> { idColumn };
            if (RecordFamilyReader.NameColumnOf(targetEntity) is { } nameColumn)
                columns.Add(nameColumn);
            columns.AddRange(payload.Keys.Select(k =>
                IsBind(k) ? FieldMappingPushLookups.LookupValueProperty(ColumnOfKey(k)) : ColumnOfKey(k)));

            var rows = await query.QueryAsync(
                set,
                $"$select={string.Join(',', columns.Distinct(StringComparer.OrdinalIgnoreCase))}&$filter={idColumn} eq {childId:D}&$top=1",
                callerSystemUserId, ct).ConfigureAwait(false);
            row = rows.FirstOrDefault(r => r.TryGetValue(idColumn, out var id)
                                           && id.ValueKind == JsonValueKind.String && Guid.TryParse(id.GetString(), out var rowId) && rowId == childId);
            if (row is null)
                return Gate.Failed;

            var lists = await IpLocalFieldMarks.ReadListsAsync(entities, [childId], ct).ConfigureAwait(false);
            if (!lists.TryGetValue(childId, out storedList))
                return Gate.Failed;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger?.LogWarning(ex, "Field-mapping push: the local-field check of {Table} {RecordId} could not read the record", targetEntity, childId);
            return Gate.Failed;
        }

        var candidates = new List<IpFieldOwnership.Candidate>();
        var keyOf = new Dictionary<string, string>(StringComparer.Ordinal);
        var tokenOf = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, wire) in payload)
        {
            var column = ColumnOfKey(key);
            var isLookup = IsBind(key);
            var (from, same) = isLookup
                ? FieldMappingPushFamily.CurrentLookup(row, column, FieldMappingPushFamily.LookupIdOf(wire as string))
                : FieldMappingPushFamily.Current(row, column, wire);
            var next = isLookup ? FieldMappingPushFamily.LookupIdOf(wire as string)?.ToString("D") : FieldMappingPushFamily.TextOf(wire);
            candidates.Add(new IpFieldOwnership.Candidate(column, from, next, same));
            keyOf[column] = key;
            tokenOf[column] = TokenFor(childId, column, row, isLookup, wire);
        }

        // Only a confirmation that echoes the token of what is there NOW counts: a changed value is asked about again.
        var confirmedColumns = (confirmed ?? [])
            .Where(c => c.RecordId == childId
                        && tokenOf.TryGetValue(c.Column.Trim().ToLowerInvariant(), out var token)
                        && string.Equals(token, c.Token, StringComparison.Ordinal))
            .Select(c => c.Column.Trim().ToLowerInvariant())
            .ToList();

        var decision = IpFieldOwnership.DecidePush(storedList, confirmedColumns, candidates);
        var written = decision.Write.Select(c => c.ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);
        var name = RecordFamilyReader.NameColumnOf(targetEntity) is { } nc
                   && row.TryGetValue(nc, out var n) && n.ValueKind == JsonValueKind.String
            ? n.GetString()
            : null;

        return new Gate(
            null,
            [.. keyOf.Where(k => !written.Contains(k.Key)).Select(k => k.Value)],
            [
                .. decision.Confirm.Select(c => new PushConfirmItem
                {
                    RecordId = childId, Name = name, Column = c.Column, Old = c.Old, New = c.New, Token = tokenOf[c.Column],
                }),
            ],
            decision.Flipped);
    }

    /// <summary>
    /// After the push's write of <paramref name="written"/> landed on one child: takes the <paramref name="confirmed"/> columns off the right's
    /// list, each only while it still holds the value this push wrote (<see cref="IpLocalFieldMarks.RemoveAsync"/>). Never throws and never
    /// fails the child: when it cannot be done the fields stay local, with one Warning, and the next push asks again.
    /// </summary>
    internal static async Task ReleaseConfirmedAsync(
        IFieldMappingDataverseService appOnly,
        Guid childId,
        IReadOnlyCollection<string> confirmed,
        IReadOnlyDictionary<string, object?> written,
        Microsoft.Extensions.Logging.ILogger logger)
    {
        var pushed = written
            .Where(w => confirmed.Contains(ColumnOfKey(w.Key), StringComparer.Ordinal))
            .Select(w => PushedValueOf(w.Key, w.Value))
            .ToList();
        if (pushed.Count == 0)
            return;

        var (result, fault) = await IpLocalFieldMarks.RemoveAsync(appOnly, childId, pushed).ConfigureAwait(false);
        if (result is not (IpLocalFieldMarks.Result.Written or IpLocalFieldMarks.Result.Unchanged))
        {
            logger.LogWarning(
                "Field-mapping push: {RecordId} was updated, but its confirmed fields stay marked as edited on the record ({Columns}): {Result} {Fault}",
                childId, string.Join(',', pushed.Select(p => p.Column)), result, fault);
        }
    }

    /// <summary>One written payload entry, with the push's own comparison of a stored value and a written one.</summary>
    private static IpLocalFieldMarks.PushedValue PushedValueOf(string key, object? wire)
    {
        var column = ColumnOfKey(key);
        var isLookup = IsBind(key);
        var property = isLookup ? FieldMappingPushLookups.LookupValueProperty(column) : column;
        return new IpLocalFieldMarks.PushedValue(column, property, held =>
        {
            var row = new Dictionary<string, JsonElement> { [property] = JsonSerializer.SerializeToElement(held) };
            if (!isLookup)
                return FieldMappingPushFamily.Current(row, column, wire).Same;
            return FieldMappingPushFamily.LookupIdOf(wire as string) is { } id
                ? FieldMappingPushFamily.CurrentLookup(row, column, id).Same
                : held is null;
        });
    }
}
