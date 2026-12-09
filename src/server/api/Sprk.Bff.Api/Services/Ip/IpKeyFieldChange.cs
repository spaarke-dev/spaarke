using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 021 (owner 2026-12-08, E1; notes/decisions.md "Edits to existing IP records"): the ONE operation that
/// changes an IP record's key fields after create. Every generic update path refuses them (<c>RecordTableRules.Ip.cs</c>:
/// fixed after create, writer-only), so a right's office, IP type, filing type, application or international number, or family,
/// and a family's IP type, change only here, and every IP check runs on the row as it will be (the invoice-family pattern).
/// </summary>
/// <remarks>
/// <para><b>Shape</b> (<c>PATCH /api/ip/{table}/{id}/key-fields</c>): a JSON object of logical names. A lookup is the bare GUID it
/// names (ADR-044) or <c>null</c> to clear it; the IP type is its choice value; a number is printed text or <c>null</c>. The
/// lifecycle is refused with <see cref="IpErrorCodes.LifecycleWrittenDirectly"/>; any other column (the derived identity
/// columns, the reference number, anything else) with <see cref="IpErrorCodes.KeyChangeInvalid"/>; a family clear with
/// <see cref="IpErrorCodes.FamilyMissing"/>. Other columns are edited as before, through the generic paths.</para>
/// <para><b>As the caller.</b> The stored row is read and the change written through the caller's own client
/// (<see cref="IDataverseUserClient"/>), so Dataverse applies their Read, Write, Append and AppendTo; a row they cannot read and a
/// row that does not exist get one 404. The checks read the records the row names as the caller
/// (<see cref="OwnedChildWrite.CallerDisplayRecords"/>).</para>
/// <para><b>Identity.</b> The identity columns are derived again from the row as it will be (<see cref="IpIdentity.DeriveAsync"/>,
/// the same derive as the create). The write is conditional on the row's version as read: a write in between answers 412 and
/// nothing is written. A 412 with the row unchanged is the identity key (the change touches no other alternate key), refused with
/// <see cref="IpErrorCodes.IdentityDuplicate"/> (409); a changed row is <see cref="IpErrorCodes.ChangeConflict"/> (409).</para>
/// <para><b>Not here (task 030).</b> Moving a right to another family moves its access: its <c>sprk_regardingipfamily</c> stamp
/// and the core-record restamp are task 030's, with the family's secure-root plumbing (merge-order rule: this path does not
/// reach master before task 030).</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: the generic update paths (the child-records PATCH, the chat
/// update tool, the playbook writers), which now refuse these columns. Extension: none of them can run the IP checks without a new
/// update hook, which the owner rejected (E1, option A3). Cost of doing nothing: a right's office, number or family could never be
/// corrected after create (a Planned right could never receive its application number).</para>
/// <para>ADR-010: a static class with its dependencies passed in; no DI registration. ADR-015: identifiers and codes are logged,
/// never a number or a title.</para>
/// </remarks>
internal static class IpKeyFieldChange
{
    /// <summary>One key field: its column, its kind, and for a lookup the target table, entity set and navigation property.</summary>
    private sealed record KeyField(string Column, FieldKind Kind, string? Table = null, string? EntitySet = null, string? Navigation = null);

    private enum FieldKind { Lookup, Choice, Text }

    private static readonly IReadOnlyDictionary<string, IReadOnlyList<KeyField>> FieldsByTable =
        new Dictionary<string, IReadOnlyList<KeyField>>(StringComparer.OrdinalIgnoreCase)
        {
            [IpFamilyInvariant.RightTable] =
            [
                new(IpIdentity.OfficeColumn, FieldKind.Lookup, "sprk_countryregion_ref", "sprk_countryregion_refs", "sprk_OfficeId"),
                new(IpIdentity.IpTypeColumn, FieldKind.Choice),
                new(IpIdentity.FilingTypeColumn, FieldKind.Lookup, IpIdentity.FilingTypeTable, "sprk_ipfilingtype_refs", "sprk_FilingTypeId"),
                new(IpIdentity.ApplicationNumberColumn, FieldKind.Text),
                new(IpIdentity.InternationalNumberColumn, FieldKind.Text),
                new(IpFamilyInvariant.FamilyColumn, FieldKind.Lookup, IpFamilyInvariant.FamilyTable, IpFamilyInvariant.FamilyEntitySet,
                    IpFamilyInvariant.FamilyNavigationProperty),
            ],
            [IpFamilyInvariant.FamilyTable] = [new(IpIdentity.IpTypeColumn, FieldKind.Choice)],
        };

    /// <summary>
    /// Task 022: the columns of a right the classification rules read besides its key fields: the stage (Planned or not), the
    /// procedural parent and the fact columns a filing type may require. Read with the right and merged into the row the checks see;
    /// never written by this operation (the patch carries only the change and the derived columns). The facts' columns are
    /// <see cref="IpClassificationRules.FactColumns"/>, so a fact code added there is read here (a test pins the two together).
    /// </summary>
    internal static readonly IReadOnlyList<(string Column, bool IsLookup, bool IsChoice)> ClassificationContext =
    [
        (IpClassificationRules.StageColumn, true, false),
        (IpClassificationRules.ParentColumn, true, false),
        ("sprk_entitysize", false, true),
        ("sprk_markform", false, true),
        ("sprk_kindofmark", false, true),
        ("sprk_register", false, false),
    ];

    private static readonly IReadOnlyList<KeyField> ContextFields =
    [
        .. ClassificationContext.Select(c => new KeyField(
            c.Column, c.IsLookup ? FieldKind.Lookup : c.IsChoice ? FieldKind.Choice : FieldKind.Text)),
    ];

    private static readonly IReadOnlyDictionary<string, string> EntitySetByTable = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        [IpFamilyInvariant.RightTable] = "sprk_iprights",
        [IpFamilyInvariant.FamilyTable] = IpFamilyInvariant.FamilyEntitySet,
    };

    /// <summary>The tables whose key fields this operation changes.</summary>
    internal static IReadOnlyCollection<string> Tables => FieldsByTable.Keys.ToArray();

    /// <summary>A refusal of the change's shape (no I/O): the code and the words.</summary>
    internal sealed record ShapeRefusal(string Code, string Detail);

    /// <summary>
    /// The change's shape: the parsed values by column (a lookup as a <see cref="Guid"/> or <c>null</c>, the IP type as a
    /// <see cref="long"/>, a number as text or <c>null</c>), or the refusal. Pure: it reads nothing.
    /// </summary>
    internal static (IReadOnlyDictionary<string, object?>? Change, ShapeRefusal? Refusal) ParseChange(string table, JsonElement body)
    {
        if (!FieldsByTable.TryGetValue(table ?? string.Empty, out var fields))
            return (null, new ShapeRefusal(IpErrorCodes.KeyChangeInvalid, $"'{table}' has no key fields changed here."));
        if (body.ValueKind != JsonValueKind.Object || !body.EnumerateObject().Any())
            return (null, new ShapeRefusal(IpErrorCodes.KeyChangeInvalid, "The change names no key field."));

        var change = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in body.EnumerateObject())
        {
            var column = property.Name.Trim().ToLowerInvariant();
            if (column == "sprk_lifecycle")
            {
                return (null, new ShapeRefusal(IpErrorCodes.LifecycleWrittenDirectly,
                    "The lifecycle follows the stage and is never written directly."));
            }

            var field = fields.FirstOrDefault(f => f.Column == column);
            if (field is null || change.ContainsKey(column))
            {
                return (null, new ShapeRefusal(IpErrorCodes.KeyChangeInvalid,
                    $"'{property.Name}' is not a key field this operation changes (or is named twice)."));
            }

            var value = property.Value;
            switch (field.Kind)
            {
                case FieldKind.Lookup when value.ValueKind == JsonValueKind.Null:
                    if (column == IpFamilyInvariant.FamilyColumn)
                        return (null, new ShapeRefusal(IpErrorCodes.FamilyMissing, "Every IP right belongs to exactly one family; it cannot be cleared."));
                    // Task 022: a right that names no filing type has nothing to classify (IpClassificationRules admits it), so the
                    // filing type could not be cleared to step around the classification rules.
                    if (column == IpIdentity.FilingTypeColumn)
                        return (null, new ShapeRefusal(IpErrorCodes.KeyChangeInvalid, "A right keeps its filing type; it can be changed to another, not cleared."));
                    change[column] = null;
                    break;
                case FieldKind.Lookup when value.ValueKind == JsonValueKind.String
                                           && Guid.TryParse(value.GetString(), out var id) && id != Guid.Empty:
                    change[column] = id;
                    break;
                case FieldKind.Choice when value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var option):
                    change[column] = (long)option;
                    break;
                case FieldKind.Text when value.ValueKind == JsonValueKind.Null:
                    change[column] = null;
                    break;
                case FieldKind.Text when value.ValueKind == JsonValueKind.String:
                    var text = value.GetString()!.Trim();
                    change[column] = text.Length == 0 ? null : text;
                    break;
                default:
                    return (null, new ShapeRefusal(IpErrorCodes.KeyChangeInvalid, $"'{property.Name}' does not hold a value of its kind."));
            }
        }

        return (change, null);
    }

    /// <summary>
    /// Applies the key-field change to <paramref name="table"/> <paramref name="id"/> as the caller: shape, read, the IP checks on
    /// the row as it will be, then one version-conditional write. The HTTP result (204, or ProblemDetails with an <c>ip_</c> code).
    /// </summary>
    internal static async Task<IResult> ApplyAsync(
        string table, Guid id, JsonElement body, IDataverseUserClient user, IGenericEntityService entities, ILogger logger,
        string traceId, CancellationToken ct)
    {
        var entity = (table ?? string.Empty).Trim().ToLowerInvariant();
        var (change, shapeRefusal) = ParseChange(entity, body);
        if (shapeRefusal is not null)
        {
            return Problem(StatusCodes.Status400BadRequest, shapeRefusal.Code, $"Nothing was changed: {shapeRefusal.Detail}", traceId);
        }

        var fields = FieldsByTable[entity];
        var entitySet = EntitySetByTable[entity];
        var path = $"{entitySet}({id:D})";

        // ── The stored row, as the caller (a row they cannot read and a missing row: one 404) ──────────────────────────
        // The key fields, and for a right the columns the classification rules read besides them (task 022; never written here).
        var contextFields = entity == IpFamilyInvariant.RightTable ? ContextFields : [];
        var stored = await user.GetAsync(
                $"{path}?$select={string.Join(",", fields.Concat(contextFields).Select(SelectName))},versionnumber", ct)
            .ConfigureAwait(false);
        if (!stored.IsSuccess)
        {
            return stored.StatusCode is StatusCodes.Status403Forbidden or StatusCodes.Status404NotFound
                ? NotFound(traceId)
                : CallerFailure(stored, traceId);
        }

        if (stored.Body is not { ValueKind: JsonValueKind.Object } storedRow || VersionOf(storedRow) is not { } version)
            return Problem(StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed, "The record could not be read, so nothing was changed.", traceId);

        var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var field in fields.Concat(contextFields))
            values[field.Column] = StoredValue(storedRow, field);
        foreach (var (column, value) in change!)
            values[column] = value;
        var row = new IpRuleRow(entity, values) { FilingTypeSiblings = IpFilingTypeReader.CallerSiblings(user) };

        // A right's links, as the caller reads them: the required-link check (FR-08) asks for their link-type codes.
        if (entity == IpFamilyInvariant.RightTable)
        {
            var links = await user.GetAsync(
                    $"sprk_iprightlinks?$select=_sprk_linktypeid_value&$expand=sprk_LinkTypeId($select=sprk_code)&$filter=_sprk_fromrightid_value eq {id:D}",
                    ct)
                .ConfigureAwait(false);
            if (!links.IsSuccess)
                return CallerFailure(links, traceId);
            if (links.Body is not { ValueKind: JsonValueKind.Object } linksBody || !linksBody.TryGetProperty("value", out var linkRows)
                || linkRows.ValueKind != JsonValueKind.Array)
            {
                return Problem(StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed,
                    "The record's links could not be read, so nothing was changed.", traceId);
            }

            row = row with
            {
                LinkTypeCodes =
                [
                    .. linkRows.EnumerateArray()
                        .Select(l => l.TryGetProperty("sprk_LinkTypeId", out var type) && type.ValueKind == JsonValueKind.Object
                                     && type.TryGetProperty("sprk_code", out var code) && code.ValueKind == JsonValueKind.String
                            ? code.GetString()
                            : null)
                        .OfType<string>(),
                ],
            };
        }

        // ── The IP checks on the row as it will be (the create's cores, in the create's order) ──────────────────────────
        var derived = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        var read = OwnedChildWrite.CallerDisplayRecords(entities, OwnedChildWrite.CallerRecordDisplay(user));
        foreach (var (_, check) in IpRightChecks.All)
        {
            PreWriteResult result;
            try
            {
                result = await check(row, read, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                logger.LogError(ex, "[IP-KEY-CHANGE] a check of {Table} {Id} faulted; nothing was changed (traceId={TraceId})", entity, id, traceId);
                return Problem(StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed,
                    "A check could not be completed, so nothing was changed.", traceId);
            }

            if (result.Refusal is { } refusal)
            {
                logger.LogWarning("[IP-KEY-CHANGE] {Table} {Id} refused: {Code} (traceId={TraceId})", entity, id, refusal.Code ?? "not_found", traceId);
                return RefusalResult(refusal, traceId);
            }

            foreach (var (column, value) in result.AdditionalColumns)
            {
                // This write carries a derived value as text or a clear only (the create's WithColumnsSet takes the same shapes,
                // plus a pair-type reference no right check adds): any other value fails closed rather than being dropped.
                if (value is not (null or string))
                {
                    logger.LogError("[IP-KEY-CHANGE] a check of {Table} {Id} derived {Column} as {Type}; nothing was changed (traceId={TraceId})",
                        entity, id, column, value.GetType().Name, traceId);
                    return Problem(StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed,
                        "A check could not be completed, so nothing was changed.", traceId);
                }

                derived[column] = value;
            }
        }

        // ── One write, as the caller, conditional on the version read ────────────────────────────────────────────────
        var patch = new JsonObject();
        foreach (var (column, value) in change)
        {
            var field = fields.First(f => f.Column == column);
            switch (field.Kind)
            {
                case FieldKind.Lookup:
                    patch[$"{field.Navigation}@odata.bind"] = value is Guid target ? $"/{field.EntitySet}({target:D})" : null;
                    break;
                case FieldKind.Choice:
                    patch[column] = (long)value!;
                    break;
                default:
                    patch[column] = (string?)value;
                    break;
            }
        }

        foreach (var (column, value) in derived)
            patch[column] = (string?)value;

        var written = await user.PatchAsync(path, patch.ToJsonString(), version, ct).ConfigureAwait(false);
        if (written.IsSuccess)
        {
            logger.LogInformation("[IP-KEY-CHANGE] {Table} {Id}: {Count} key field(s) changed (traceId={TraceId})",
                entity, id, change.Count, traceId);
            return Results.NoContent();
        }

        if (written.StatusCode == StatusCodes.Status412PreconditionFailed)
        {
            // The row's version as it is now: unchanged, the 412 was the identity key; changed, someone wrote in between.
            var now = await user.GetAsync($"{path}?$select=versionnumber", ct).ConfigureAwait(false);
            var unchanged = now is { IsSuccess: true, Body: { ValueKind: JsonValueKind.Object } nowRow } && VersionOf(nowRow) == version;
            logger.LogWarning("[IP-KEY-CHANGE] {Table} {Id} refused at the write: {Code} (traceId={TraceId})", entity, id,
                unchanged ? IpErrorCodes.IdentityDuplicate : IpErrorCodes.ChangeConflict, traceId);
            return unchanged
                ? Problem(StatusCodes.Status409Conflict, IpErrorCodes.IdentityDuplicate,
                    "Another IP right already has this office, IP type, number and identity discriminator, so nothing was changed.", traceId)
                : Problem(StatusCodes.Status409Conflict, IpErrorCodes.ChangeConflict,
                    "The record changed while this change was being checked, so nothing was changed. Reload it and try again.", traceId);
        }

        logger.LogWarning("[IP-KEY-CHANGE] {Table} {Id}: the write failed (status {Status}, {ErrorCode}) (traceId={TraceId})",
            entity, id, written.StatusCode, written.ErrorCode, traceId);
        return written.StatusCode == StatusCodes.Status404NotFound ? NotFound(traceId) : CallerFailure(written, traceId);
    }

    /// <summary>A pre-write refusal of a check, in this operation's contract (the create path's statuses).</summary>
    private static IResult RefusalResult(PreWriteRefusal refusal, string traceId) => refusal switch
    {
        { ParentUnavailable: true } => Problem(StatusCodes.Status404NotFound, IpErrorCodes.RecordNotFound,
            "A record this change names was not found, or you do not have permission to use it. Nothing was changed.", traceId),
        { ClientFailure: { } failure } => CallerFailure(failure, traceId),
        { IsUndecided: true } => Problem(StatusCodes.Status500InternalServerError, refusal.Code!, $"Nothing was changed: {refusal.Detail}.", traceId),
        _ => Problem(StatusCodes.Status400BadRequest, refusal.Code!, $"Nothing was changed: {refusal.Detail}.", traceId),
    };

    /// <summary>The <c>$select</c> name of a key field: a lookup by its Web API value name.</summary>
    private static string SelectName(KeyField field) => field.Kind == FieldKind.Lookup ? $"_{field.Column}_value" : field.Column;

    private static object? StoredValue(JsonElement row, KeyField field)
    {
        if (!row.TryGetProperty(SelectName(field), out var value) || value.ValueKind == JsonValueKind.Null)
            return null;
        return field.Kind switch
        {
            FieldKind.Lookup => value.ValueKind == JsonValueKind.String && Guid.TryParse(value.GetString(), out var id) ? id : null,
            FieldKind.Choice => value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var option) ? option : null,
            _ => value.ValueKind == JsonValueKind.String ? value.GetString() : null,
        };
    }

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

    private static IResult NotFound(string traceId) =>
        Problem(StatusCodes.Status404NotFound, IpErrorCodes.RecordNotFound, "The record was not found.", traceId);

    /// <summary>The caller's own Dataverse failure: its status kept (401/403 as 403, a 5xx or no status as 503), never its text.</summary>
    private static IResult CallerFailure(DataverseUserResponse failure, string traceId)
    {
        var status = failure.StatusCode switch
        {
            StatusCodes.Status400BadRequest => StatusCodes.Status400BadRequest,
            StatusCodes.Status401Unauthorized or StatusCodes.Status403Forbidden => StatusCodes.Status403Forbidden,
            StatusCodes.Status404NotFound => StatusCodes.Status404NotFound,
            StatusCodes.Status429TooManyRequests => StatusCodes.Status429TooManyRequests,
            _ => StatusCodes.Status503ServiceUnavailable,
        };
        return Problem(status, failure.ErrorCode ?? RecordCreationRefusal.UpstreamCode, status switch
        {
            StatusCodes.Status400BadRequest => "Dataverse refused the change as written, so nothing was changed.",
            StatusCodes.Status403Forbidden => "You do not have permission to make this change, so nothing was changed.",
            StatusCodes.Status404NotFound => "A record this change names was not found, so nothing was changed.",
            StatusCodes.Status429TooManyRequests => "Dataverse is busy, so nothing was changed. Try again in a moment.",
            _ => "Dataverse could not be reached, so nothing was changed. Try again in a few minutes.",
        }, traceId);
    }

    private static IResult Problem(int status, string code, string detail, string traceId) =>
        Results.Problem(statusCode: status, title: status switch
        {
            StatusCodes.Status400BadRequest => "Invalid request",
            StatusCodes.Status403Forbidden => "Not permitted",
            StatusCodes.Status404NotFound => "Not found",
            StatusCodes.Status409Conflict => "Conflict",
            _ => "Record not saved",
        }, detail: detail, extensions: new Dictionary<string, object?>
        {
            ["errorCode"] = code,
            ["reasonCode"] = code,
            ["correlationId"] = traceId,
        });
}
