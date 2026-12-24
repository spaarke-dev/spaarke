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
/// spaarke-ip-module-r1 (FR-13, FR-20; DEF-31): how a push treats the fields of a right. A field that still holds what the family gave last is
/// written; one that was changed on the right is a Confirm item. The decision is <see cref="IpFamilyValues.Decide"/>; this class is the push's
/// side of it, for the preview and the apply alike (<see cref="DecideAll"/>).
/// </summary>
/// <remarks>
/// <para><b>Never silent.</b> A field that may have been changed on the right is kept unless the person confirmed it: the confirmation names the
/// record, the column and the <see cref="PushConfirmItem.Token"/> of the item they were shown, so a value that changed since the preview is
/// asked about again (a stale-confirm guard, not an authorization: see <see cref="TokenFor"/>).</para>
/// <para><b>Who reads and writes (ADR-002).</b> The person's own query decides which rights are looked at and which old values may be shown. The
/// values compared, and the record of what the family gave, are read AS THE APPLICATION (<see cref="IpFamilyValueWriter"/>), for those rights
/// only: a value the person can't see is never taken for an empty one. The values are written by the push's own write as the person. Around
/// it, when the source is the family, the application marks the columns before (<see cref="MarkAsync"/>, only for a right the person may write)
/// and records the values after (<see cref="RecordAsync"/>).</para>
/// <para><b>Additive.</b> Only a table with a value record (<see cref="IpFamilyValues.Tracks"/>, the right) is touched. Ids and column names only
/// are logged, never a value (ADR-015).</para>
/// </remarks>
internal static class FieldMappingPushFamilyValues
{
    /// <summary>The fixed text of a child that could not be checked. Names no record and no value.</summary>
    internal const string UnreadableMessage = "Not written: the record could not be checked for fields edited on it, so it was left unchanged.";

    /// <summary>The fixed text of a child that kept changing while it was decided on. Names no record and no value.</summary>
    internal const string ChangedMeanwhileMessage = "Not written: the record changed while it was updated; try again.";

    /// <summary>The fixed text on a result for a field kept because it may have been changed on the record.</summary>
    internal const string KeptMessage = "Kept: this field may have been edited on this record; confirm to overwrite it with the family's value.";

    /// <summary>Shown for an old value that the person's own read did not return.</summary>
    internal const string HiddenValue = "A value you can't see";

    private const string BindSuffix = "@odata.bind";

    /// <summary>The column a payload key writes: a bind key without its suffix, lower case.</summary>
    internal static string ColumnOfKey(string key) =>
        (key.EndsWith(BindSuffix, StringComparison.Ordinal) ? key[..^BindSuffix.Length] : key).ToLowerInvariant();

    internal static bool IsBind(string key) => key.EndsWith(BindSuffix, StringComparison.Ordinal);

    /// <summary>
    /// The confirmation token of one value: it binds record, column, the value the field holds now (as the application reads it) and the
    /// value the push would write, both in their canonical form. Opaque to the client.
    /// </summary>
    /// <remarks>
    /// <b>What the token is, and is not (uac-r2 review of task 035).</b> It is an UNKEYED hash (SHA-256, no secret); it is not a signature
    /// and not a credential. It grants nothing: a confirmed overwrite is written as the CALLER (the push's own write), so Dataverse still
    /// checks the caller's Write on the record and the column, and the person could write the value without a token. Its one job is to be
    /// a STALE-CONFIRM guard: a confirmation counts only while the field still holds the old value and the family still gives the new
    /// value, so a value that changed since the preview is asked about again. Do not rely on it for authorization, and do not add a
    /// secret to it: nothing here is a trust boundary.
    /// </remarks>
    private static string TokenFor(Guid recordId, string column, string? held, string? next)
    {
        var text = $"{recordId:D}\n{column}\n{held}\n{next}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..24];
    }

    // ── The decision, for the preview and the apply ───────────────────────────────────────────────────────────────────

    /// <summary>What one payload entry is to one right.</summary>
    /// <param name="Old">What the field holds now, as text the person may see: <c>null</c> when empty, <see cref="HiddenValue"/> when their own
    /// read did not return it.</param>
    internal sealed record Decided(string Key, string Column, object? Wire, IpFamilyValues.State State, string? Old, string Token, bool Recorded);

    /// <summary>
    /// Decides every entry of <paramref name="payload"/> for one right: the ONE place the preview and the apply ask
    /// <see cref="IpFamilyValues.Decide"/>.
    /// </summary>
    /// <param name="callerRow">The right as the person's own query returned it: only for what may be shown.</param>
    /// <param name="right">The right as the application read it: what is compared.</param>
    internal static IReadOnlyList<Decided> DecideAll(
        Guid rightId, Dictionary<string, JsonElement> callerRow, IpFamilyValueWriter.Right right, IReadOnlyDictionary<string, object?> payload)
    {
        var decided = new List<Decided>(payload.Count);
        foreach (var (key, wire) in payload)
        {
            var column = ColumnOfKey(key);
            var stored = right.Values.GetValueOrDefault(column);
            var held = IpFamilyValues.Canonical(stored);
            var kind = IpFamilyValues.KindOf(stored) ?? IpFamilyValues.Kind.Text;
            var next = IpFamilyValues.Canonical(wire, kind);

            string? old = null;
            if (held != IpFamilyValues.Empty)
            {
                var property = IsBind(key) ? FieldMappingPushLookups.LookupValueProperty(column) : column;
                var seen = held is not null && callerRow.TryGetValue(property, out var value) && IpFamilyValues.Canonical(value, kind) == held;
                old = !seen ? HiddenValue
                    : IsBind(key) ? FieldMappingPushFamily.CurrentLookup(callerRow, column, null).From
                    : FieldMappingPushFamily.Current(callerRow, column, wire).From;
            }

            var state = IpFamilyValues.Decide(rightId, column, right.Entries, held, next);
            decided.Add(new Decided(
                key, column, wire, state, old, TokenFor(rightId, column, held, next),
                Recorded: held is not null && right.Entries.TryGetValue(column, out var entry)
                                           && entry == IpFamilyValues.Fingerprint(rightId, column, held)));
        }

        return decided;
    }

    // ── The apply ─────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>What the apply does with one right.</summary>
    /// <param name="Failure">Not <c>null</c>: the right could not be checked and is not written (fail closed); the fixed text.</param>
    /// <param name="KeptKeys">Payload keys not to write: fields that may have been changed on the right and were not confirmed.</param>
    /// <param name="SameKeys">Payload keys not to write: fields that hold the family's value already.</param>
    /// <param name="Confirm">The Confirm items for what was kept.</param>
    /// <param name="Give">What to record once the values are written (<see cref="RecordAsync"/>); empty when nothing is to be.</param>
    /// <param name="Right">The right this was decided on, as the application read it; <c>null</c> on a failure.</param>
    internal sealed record Gate(
        string? Failure,
        IReadOnlyList<string> KeptKeys,
        IReadOnlyList<string> SameKeys,
        IReadOnlyList<PushConfirmItem> Confirm,
        IReadOnlyList<IpFamilyValues.Candidate> Give,
        IpFamilyValueWriter.Right? Right)
    {
        internal static Gate Failed { get; } = new(UnreadableMessage, [], [], [], [], null);
    }

    /// <summary>The columns of a right could not be marked, so its values were not written.</summary>
    /// <param name="rowChanged">The right changed since it was decided on: it may be read and decided again.</param>
    internal sealed class NotMarkedException(bool rowChanged, Exception inner) : Exception("The right was not marked, so it is not written.", inner)
    {
        internal bool RowChanged { get; } = rowChanged;
    }

    /// <summary>
    /// Decides one right's payload: the person's own query first, then, for the row it returned, the values and the record as the
    /// application. With no reader, an unreadable right or a failed read the answer is <see cref="Gate.Failed"/>: the right is not written
    /// (a push never overwrites what it could not check).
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
        IpFamilyValueWriter.Right? right;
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

            var rights = await IpFamilyValueWriter.ReadAsync(entities, [childId], payload.Keys.Select(ColumnOfKey), ct).ConfigureAwait(false);
            if (!rights.TryGetValue(childId, out right))
                return Gate.Failed;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger?.LogWarning(ex, "Field-mapping push: {Table} {RecordId} could not be checked for fields edited on it", targetEntity, childId);
            return Gate.Failed;
        }

        var name = RecordFamilyReader.NameColumnOf(targetEntity) is { } nc
                   && row.TryGetValue(nc, out var n) && n.ValueKind == JsonValueKind.String
            ? n.GetString()
            : null;
        var kept = new List<string>();
        var same = new List<string>();
        var confirm = new List<PushConfirmItem>();
        var give = new List<IpFamilyValues.Candidate>();
        foreach (var item in DecideAll(childId, row, right, payload))
        {
            if (item.State == IpFamilyValues.State.AlreadyTheSame)
            {
                same.Add(item.Key);
                if (!item.Recorded)
                    give.Add(new IpFamilyValues.Candidate(item.Column, item.Wire));
                continue;
            }

            // Only a confirmation that echoes the token of what is there NOW counts: a changed value is asked about again.
            if (!IpFamilyValues.FollowsTheFamily(item.State) && confirmed?.Any(c => c.RecordId == childId
                    && string.Equals(c.Column.Trim(), item.Column, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(c.Token, item.Token, StringComparison.Ordinal)) != true)
            {
                kept.Add(item.Key);
                confirm.Add(new PushConfirmItem
                {
                    RecordId = childId,
                    Name = name,
                    Column = item.Column,
                    Old = item.Old,
                    New = IsBind(item.Key) ? FieldMappingPushFamily.LookupIdOf(item.Wire as string)?.ToString("D") : FieldMappingPushFamily.TextOf(item.Wire),
                    Token = item.Token,
                });
                continue;
            }

            give.Add(new IpFamilyValues.Candidate(item.Column, item.Wire));
        }

        return new Gate(null, kept, same, confirm, give, right);
    }

    /// <summary>
    /// The application's step right before the person's write: every column that write holds is marked as changed
    /// (<see cref="IpFamilyValueWriter.MarkAsync"/>) on the version <paramref name="gate"/> was decided on. Only for a push whose source is the
    /// family. When it cannot be done the person's write must not run: <see cref="NotMarkedException"/>.
    /// </summary>
    internal static async Task MarkAsync(
        IGenericEntityService? entities, FieldMappingPushSourceGate source, Guid childId, Gate gate, IEnumerable<string> keys, CancellationToken ct)
    {
        if (!source.IsFrom(IpFamilyInvariant.FamilyTable))
            return;

        var given = gate.Give.Select(g => g.Column).ToHashSet(StringComparer.Ordinal);
        var columns = keys.Select(ColumnOfKey).Where(given.Contains).Distinct(StringComparer.Ordinal).ToList();
        if (columns.Count == 0)
            return;

        try
        {
            await IpFamilyValueWriter.MarkAsync(entities!, childId, gate.Right!, columns, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            throw new NotMarkedException(ex is System.Data.DBConcurrencyException, ex);
        }
    }

    /// <summary>
    /// Records what the push gave one right (<see cref="Gate.Give"/>), as the application, once the values are written. Only for a push whose
    /// source is the family: a value from any other source counts as a change made on the right. Never throws and never fails the child.
    /// </summary>
    internal static Task RecordAsync(
        IGenericEntityService? entities, FieldMappingPushSourceGate source, Guid childId, Gate gate, Microsoft.Extensions.Logging.ILogger logger) =>
        entities is null || gate.Right is null || !source.IsFrom(IpFamilyInvariant.FamilyTable)
            ? Task.CompletedTask
            : IpFamilyValueWriter.RecordAsync(entities, childId, gate.Give, gate.Right.Entries, "push", logger);

    /// <summary>
    /// <see cref="RecordAsync"/> for a right whose fields all hold the family's values already. No write of the person's says that they may write
    /// this right, so that is asked first (<paramref name="mayWrite"/>, as the person), with the source rule. An answer that cannot be had
    /// records nothing, and never fails the child: nothing was to be written.
    /// </summary>
    internal static async Task RecordUnwrittenAsync(
        IGenericEntityService? entities,
        FieldMappingPushSourceGate source,
        Func<Guid, CancellationToken, Task<bool>> mayWrite,
        string targetEntity,
        Guid childId,
        Gate gate,
        IReadOnlyDictionary<string, object?> alreadyTheSame,
        Microsoft.Extensions.Logging.ILogger logger,
        CancellationToken ct)
    {
        if (!source.IsFrom(IpFamilyInvariant.FamilyTable)
            || await source.RefusalForChildAsync(targetEntity, childId, alreadyTheSame, ct).ConfigureAwait(false) is not null
            || !await mayWrite(childId, ct).ConfigureAwait(false))
        {
            return;
        }

        await RecordAsync(entities, source, childId, gate, logger).ConfigureAwait(false);
    }
}
