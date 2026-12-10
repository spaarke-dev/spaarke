using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 035 (DEF-6, FR-13; owner's E1 pattern 2026-12-08): the ONE operation that changes an inventor link or
/// an ownership row after create, <c>PATCH /api/ip/{table}/{id}/party</c>. The columns the party rules decide on (the target, the
/// order, the share, the owner, the period) and <c>sprk_inheritedfromfamily</c> are
/// <see cref="RecordTableRule.FixedAfterCreateColumns"/> on both tables, so every generic update path refuses them; this operation
/// takes the change, reads the stored row AS THE CALLER, runs <see cref="IpPartyRules.CheckAsync"/> (which runs
/// <see cref="IpPartyRules.CheckInventorOrders"/> over the right's or family's links) on the row as it will be, and writes once,
/// version-conditionally, as the caller. A row that changes is local, so the same write clears <c>sprk_inheritedfromfamily</c>
/// (FR-13: a local edit clears it; the family's later changes then ask a Confirm instead of overwriting it).
/// </summary>
/// <remarks>
/// <para><b>Not covered, by design.</b> The target (<c>sprk_familyid</c>, <c>sprk_rightid</c>) is never changed: a row that belongs on
/// another right or family is deleted and created again, so the family stamp (ADR-034) never has to follow a moved row. A column
/// outside <see cref="Fields"/> is refused (<see cref="IpErrorCodes.KeyChangeInvalid"/>); the as-filed details and the
/// remuneration facts stay editable through the generic update.</para>
/// <para><b>As the caller.</b> The stored row, the siblings and the write all go through the caller's own client
/// (<see cref="IDataverseUserClient"/>), so Dataverse applies their Read and Write privileges. A row the caller cannot read and one
/// that does not exist answer the one 404 (<see cref="IpErrorCodes.RecordNotFound"/>). A fault or an unreadable sibling list is
/// 500 <see cref="IpErrorCodes.CheckFailed"/> and nothing is written (fail closed).</para>
/// <para><b>Component justification (CLAUDE.md §10, §11).</b> <i>Existing:</i> <see cref="IpKeyFieldChange"/> (the same shape for a
/// right) and the generic update, which the E1 lock now refuses for these columns. <i>Extension:</i> not a variant of the key-field
/// change: its field table, stored read and rule list are a right's; sharing them would couple two tables' change rules. It reuses
/// that class's problem and refusal helpers. <i>Cost of doing nothing:</i> a party row's order, share or period can be written to a
/// value the rules refuse (two inventors with one order, a share over 100, an ownership ending before it starts) and the effective
/// inventors and current owners (task 026) read it wrongly.</para>
/// <para><b>Known limits of the order check (uac-r2 review of task 035, decided: documented, not closed here).</b>
/// (1) <i>Concurrent changes.</i> The order rule reads the right's other links, then this row is written conditionally on THIS
/// row's version only. Two changes to two different rows of one right (or a change racing a create), checked at the same moment,
/// can each pass against the other's old state and both land, leaving two links with one order. The version check cannot see the
/// other row, and Dataverse holds no uniqueness constraint on the order. A re-read after the write was considered and not built:
/// it can only report the duplicate after it has landed (it cannot undo it; a compensating write is a second, equally racy write
/// that can lose a user's edit), and it does not close the window for the other writer. A uniqueness constraint in Dataverse would
/// close it; that is a schema decision for the owner. The effect is bounded: two inventors share an order until one is changed
/// (the rule refuses the next change that meets it); no value is lost. (2) <i>Partial visibility.</i> The siblings are read as the caller
/// (<see cref="CallerSiblings"/>), so a link the caller's Read does not reach is not in the check, and an order held only by such
/// a link passes. Reading them as the application would answer (through a refusal) about rows the caller may not see, which the
/// module never does (ADR-002, owner's E1 pattern). A right's links follow the right's access, so a caller who may change a
/// link normally reads its siblings. The create path's sibling reader has both limits too (<see cref="IpRuleRow.PartySiblings"/>).</para>
/// <para>ADR-010: a static class; no DI registration. ADR-015: ids and codes are logged, never a value.</para>
/// </remarks>
internal static class IpPartyChange
{
    private enum Kind { Whole, Decimal, Date, Lookup }

    /// <summary>One column this operation changes: its kind and, for a lookup, its entity set and navigation property.</summary>
    private sealed record Field(string Column, Kind Kind, string? EntitySet = null, string? Navigation = null);

    private static readonly IReadOnlyDictionary<string, IReadOnlyList<Field>> Fields =
        new Dictionary<string, IReadOnlyList<Field>>(StringComparer.OrdinalIgnoreCase)
        {
            [IpPartyRules.InventorLinkTable] =
            [
                new(IpPartyRules.OrderColumn, Kind.Whole),
                new(IpPartyRules.ShareColumn, Kind.Decimal),
            ],
            [IpPartyRules.OwnershipTable] =
            [
                new(IpPartyRules.OrganizationColumn, Kind.Lookup, "sprk_organizations", "sprk_OrganizationId"),
                new(IpPartyRules.ContactColumn, Kind.Lookup, "contacts", "sprk_ContactId"),
                new(IpPartyRules.ShareColumn, Kind.Decimal),
                new(IpPartyRules.FromDateColumn, Kind.Date),
                new(IpPartyRules.ToDateColumn, Kind.Date),
            ],
        };

    private static readonly IReadOnlyDictionary<string, string> EntitySetByTable = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        [IpPartyRules.InventorLinkTable] = "sprk_ipinventorlinks",
        [IpPartyRules.OwnershipTable] = "sprk_ipownerships",
    };

    /// <summary>The tables this operation changes.</summary>
    internal static IReadOnlyCollection<string> Tables => Fields.Keys.ToArray();

    /// <summary>The columns of <paramref name="table"/> this operation changes (empty for another table).</summary>
    internal static IReadOnlyList<string> ChangeableColumns(string table) =>
        Fields.TryGetValue(table ?? string.Empty, out var fields) ? [.. fields.Select(f => f.Column)] : [];

    // ── The change's shape (pure) ────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The change's shape: the parsed values by column (a lookup as a <see cref="Guid"/> or <c>null</c>, the order as a
    /// <see cref="long"/>, the share as a <see cref="decimal"/>, a date as <c>yyyy-MM-dd</c> text), or the refusal. A value of the
    /// wrong kind, a column this operation does not change and a column named twice are refused. Pure: it reads nothing.
    /// </summary>
    internal static (IReadOnlyDictionary<string, object?>? Change, IpKeyFieldChange.ShapeRefusal? Refusal) ParseChange(string table, JsonElement body)
    {
        if (!Fields.TryGetValue(table ?? string.Empty, out var fields))
            return (null, new IpKeyFieldChange.ShapeRefusal(IpErrorCodes.KeyChangeInvalid, $"'{table}' has no party columns changed here."));
        if (body.ValueKind != JsonValueKind.Object || !body.EnumerateObject().Any())
            return (null, new IpKeyFieldChange.ShapeRefusal(IpErrorCodes.KeyChangeInvalid, "The change names no column."));

        var change = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in body.EnumerateObject())
        {
            var column = property.Name.Trim().ToLowerInvariant();
            var field = fields.FirstOrDefault(f => f.Column == column);
            if (field is null || change.ContainsKey(column))
            {
                return (null, new IpKeyFieldChange.ShapeRefusal(IpErrorCodes.KeyChangeInvalid,
                    $"'{property.Name}' is not a column this operation changes (or is named twice)."));
            }

            var value = property.Value;
            switch (field.Kind)
            {
                case Kind.Lookup when value.ValueKind == JsonValueKind.Null:
                    change[column] = null;
                    break;
                case Kind.Lookup when value.ValueKind == JsonValueKind.String && Guid.TryParse(value.GetString(), out var id) && id != Guid.Empty:
                    change[column] = id;
                    break;
                case Kind.Whole when value.ValueKind == JsonValueKind.Null:
                case Kind.Decimal when value.ValueKind == JsonValueKind.Null:
                case Kind.Date when value.ValueKind == JsonValueKind.Null:
                    change[column] = null;
                    break;
                case Kind.Whole when value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var whole):
                    change[column] = whole;
                    break;
                case Kind.Decimal when value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var share):
                    change[column] = share;
                    break;
                case Kind.Date when value.ValueKind == JsonValueKind.String && NormalizeDate(value.GetString()) is { } date:
                    change[column] = date;
                    break;
                default:
                    return (null, new IpKeyFieldChange.ShapeRefusal(IpErrorCodes.KeyChangeInvalid, $"'{property.Name}' does not hold a value of its kind."));
            }
        }

        return (change, null);
    }

    /// <summary>A date as <c>yyyy-MM-dd</c> text (the first ten characters of a date-time as stored); <c>null</c> when it is not one.</summary>
    internal static string? NormalizeDate(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        var head = text.Trim();
        head = head.Length >= 10 ? head[..10] : head;
        return DateOnly.TryParseExact(head, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : null;
    }

    // ── The operation ────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Applies the change to <paramref name="table"/> <paramref name="id"/> as the caller: shape, read, the party rules on the row as
    /// it will be, then one version-conditional write that also clears the inherited flag. The HTTP result: 204 (also when the change
    /// leaves every value as it is: nothing is written), or ProblemDetails with an <c>ip_</c> code.
    /// </summary>
    internal static async Task<IResult> ApplyAsync(
        string table, Guid id, JsonElement body, IDataverseUserClient user, ILogger logger, string traceId, CancellationToken ct)
    {
        var entity = (table ?? string.Empty).Trim().ToLowerInvariant();
        var (change, shapeRefusal) = ParseChange(entity, body);
        if (shapeRefusal is not null)
            return IpKeyFieldChange.Problem(StatusCodes.Status400BadRequest, shapeRefusal.Code, $"Nothing was changed: {shapeRefusal.Detail}", traceId);

        var fields = Fields[entity];
        var path = $"{EntitySetByTable[entity]}({id:D})";

        // ── The stored row, as the caller (a row they cannot read and a missing row: one 404) ───────────────────────────
        var stored = await user.GetAsync($"{path}?$select={SelectList(entity)}", ct).ConfigureAwait(false);
        if (!stored.IsSuccess)
        {
            return stored.StatusCode is StatusCodes.Status403Forbidden or StatusCodes.Status404NotFound
                ? IpKeyFieldChange.NotFound(traceId)
                : IpKeyFieldChange.CallerFailure(stored, traceId);
        }

        if (stored.Body is not { ValueKind: JsonValueKind.Object } storedRow || VersionOf(storedRow) is not { } version)
        {
            return IpKeyFieldChange.Problem(StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed,
                "The record could not be read, so nothing was changed.", traceId);
        }

        var values = ReadValues(entity, storedRow);
        var changed = change!.Where(c => !SameValue(values.GetValueOrDefault(c.Key), c.Value)).ToList();
        if (changed.Count == 0)
            return Results.NoContent();

        foreach (var (column, value) in change!)
            values[column] = value;
        var row = new IpRuleRow(entity, values) { PartySiblings = CallerSiblings(user), SelfId = id };

        // ── The party rules on the row as it will be (the create's core; the set rule over the siblings with this row in place) ─
        PreWriteResult result;
        try
        {
            result = await IpPartyRules.CheckAsync(row, read: null, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogError(ex, "[IP-PARTY-CHANGE] the check of {Table} {Id} faulted; nothing was changed (traceId={TraceId})", entity, id, traceId);
            return IpKeyFieldChange.Problem(StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed,
                "A check could not be completed, so nothing was changed.", traceId);
        }

        if (result.Refusal is { } refusal)
        {
            logger.LogWarning("[IP-PARTY-CHANGE] {Table} {Id} refused: {Code} (traceId={TraceId})", entity, id, refusal.Code ?? "not_found", traceId);
            return IpKeyFieldChange.RefusalResult(refusal, traceId);
        }

        // ── One write, as the caller, conditional on the version read; the row is local from now on ──────────────────────
        var patch = new JsonObject();
        foreach (var (column, value) in changed)
        {
            var field = fields.First(f => f.Column == column);
            switch (field.Kind)
            {
                case Kind.Lookup:
                    patch[$"{field.Navigation}@odata.bind"] = value is Guid target ? $"/{field.EntitySet}({target:D})" : null;
                    break;
                case Kind.Whole:
                    patch[column] = value is long whole ? whole : null;
                    break;
                case Kind.Decimal:
                    patch[column] = value is decimal share ? share : null;
                    break;
                default:
                    patch[column] = value as string;
                    break;
            }
        }

        patch[IpFieldOwnership.InheritedFromFamilyColumn] = false;

        var written = await user.PatchAsync(path, patch.ToJsonString(), version, ct).ConfigureAwait(false);
        if (written.IsSuccess)
        {
            logger.LogInformation("[IP-PARTY-CHANGE] {Table} {Id}: {Count} column(s) changed (traceId={TraceId})", entity, id, changed.Count, traceId);
            return Results.NoContent();
        }

        if (written.StatusCode == StatusCodes.Status412PreconditionFailed)
        {
            logger.LogWarning("[IP-PARTY-CHANGE] {Table} {Id} refused at the write: {Code} (traceId={TraceId})", entity, id, IpErrorCodes.ChangeConflict, traceId);
            return IpKeyFieldChange.Problem(StatusCodes.Status409Conflict, IpErrorCodes.ChangeConflict,
                "The record changed while this change was being checked, so nothing was changed. Reload it and try again.", traceId);
        }

        logger.LogWarning("[IP-PARTY-CHANGE] {Table} {Id}: the write failed (status {Status}, {ErrorCode}) (traceId={TraceId})",
            entity, id, written.StatusCode, written.ErrorCode, traceId);
        return written.StatusCode == StatusCodes.Status404NotFound ? IpKeyFieldChange.NotFound(traceId) : IpKeyFieldChange.CallerFailure(written, traceId);
    }

    // ── The set rule's reader ────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// <see cref="IpPartyRules.PartySiblings"/> as the caller (<paramref name="user"/>'s own client): one query of the inventor links
    /// whose right (or family) is the one given. A failed, malformed or paged answer (more rows than one page) is <c>null</c>, so the
    /// rule that asked fails closed. A link the caller cannot read is not seen (the caller's own reading, as every IP read here): a
    /// known limit of the order check, as is the race between two checks at the same moment (see the class remarks).
    /// </summary>
    internal static IpPartyRules.PartySiblings CallerSiblings(IDataverseUserClient user)
    {
        ArgumentNullException.ThrowIfNull(user);
        return async (familyId, rightId, ct) =>
        {
            if ((familyId is null) == (rightId is null))
                return null;

            var target = rightId is { } right
                ? $"_{IpPartyRules.RightColumn}_value eq {right:D}"
                : $"_{IpPartyRules.FamilyColumn}_value eq {familyId!.Value:D}";
            var answer = await user.GetAsync(
                $"sprk_ipinventorlinks?$select=sprk_ipinventorlinkid,_{IpPartyRules.InventorColumn}_value,_{IpPartyRules.FamilyColumn}_value," +
                $"_{IpPartyRules.RightColumn}_value,{IpPartyRules.OrderColumn},{IpFieldOwnership.InheritedFromFamilyColumn}&$filter={target}", ct)
                .ConfigureAwait(false);
            if (!answer.IsSuccess
                || answer.Body is not { ValueKind: JsonValueKind.Object } payload
                || !payload.TryGetProperty("value", out var rows) || rows.ValueKind != JsonValueKind.Array
                || payload.TryGetProperty("@odata.nextLink", out _))
            {
                return null;
            }

            var links = new List<IpPartyRules.InventorLink>();
            foreach (var row in rows.EnumerateArray())
            {
                if (row.ValueKind != JsonValueKind.Object || GuidOf(row, "sprk_ipinventorlinkid") is not { } linkId)
                    return null;
                links.Add(new IpPartyRules.InventorLink(
                    linkId,
                    GuidOf(row, $"_{IpPartyRules.InventorColumn}_value") ?? Guid.Empty,
                    GuidOf(row, $"_{IpPartyRules.FamilyColumn}_value"),
                    GuidOf(row, $"_{IpPartyRules.RightColumn}_value"),
                    row.TryGetProperty(IpPartyRules.OrderColumn, out var order) && order.ValueKind == JsonValueKind.Number && order.TryGetInt32(out var n) ? n : null,
                    row.TryGetProperty(IpFieldOwnership.InheritedFromFamilyColumn, out var flag) && flag.ValueKind == JsonValueKind.True));
            }

            return links;
        };
    }

    // ── The stored row ───────────────────────────────────────────────────────────────────────────────────────────────

    private static string SelectList(string entity) => string.Join(",", ReadColumns(entity));

    private static IEnumerable<string> ReadColumns(string entity)
    {
        yield return "versionnumber";
        yield return $"_{IpPartyRules.FamilyColumn}_value";
        yield return $"_{IpPartyRules.RightColumn}_value";
        if (entity == IpPartyRules.InventorLinkTable)
            yield return $"_{IpPartyRules.InventorColumn}_value";
        foreach (var field in Fields[entity])
            yield return field.Kind == Kind.Lookup ? $"_{field.Column}_value" : field.Column;
    }

    /// <summary>The stored row as the party rules read it: the target and inventor lookups, and each changeable column in its parsed kind.</summary>
    private static Dictionary<string, object?> ReadValues(string entity, JsonElement row)
    {
        var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            [IpPartyRules.FamilyColumn] = GuidOf(row, $"_{IpPartyRules.FamilyColumn}_value"),
            [IpPartyRules.RightColumn] = GuidOf(row, $"_{IpPartyRules.RightColumn}_value"),
        };
        if (entity == IpPartyRules.InventorLinkTable)
            values[IpPartyRules.InventorColumn] = GuidOf(row, $"_{IpPartyRules.InventorColumn}_value");

        foreach (var field in Fields[entity])
        {
            values[field.Column] = field.Kind switch
            {
                Kind.Lookup => GuidOf(row, $"_{field.Column}_value"),
                Kind.Whole => row.TryGetProperty(field.Column, out var w) && w.ValueKind == JsonValueKind.Number && w.TryGetInt64(out var whole) ? whole : null,
                Kind.Decimal => row.TryGetProperty(field.Column, out var d) && d.ValueKind == JsonValueKind.Number && d.TryGetDecimal(out var share) ? share : null,
                _ => row.TryGetProperty(field.Column, out var t) && t.ValueKind == JsonValueKind.String ? NormalizeDate(t.GetString()) : null,
            };
        }

        return values;
    }

    private static bool SameValue(object? stored, object? wanted) => stored switch
    {
        null => wanted is null,
        decimal d => wanted is decimal e && d == e,
        _ => Equals(stored, wanted),
    };

    private static Guid? GuidOf(JsonElement row, string name) =>
        row.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && Guid.TryParse(value.GetString(), out var id) && id != Guid.Empty
            ? id
            : null;

    private static long? VersionOf(JsonElement row)
    {
        if (!row.TryGetProperty("versionnumber", out var v))
            return null;
        return v.ValueKind switch
        {
            JsonValueKind.Number when v.TryGetInt64(out var n) => n,
            JsonValueKind.String when long.TryParse(v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var s) => s,
            _ => null,
        };
    }
}
