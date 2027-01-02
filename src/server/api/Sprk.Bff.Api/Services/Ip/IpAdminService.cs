using System.Data;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Spaarke.Dataverse.Ip.Registration;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Signals;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 027 (FR-04, FR-15, FR-27): the operations behind <c>/api/ip/admin</c>. The routes are gated on the IP
/// Administrator role (<c>IpAdministratorAuthorizationFilter</c>); this class decides WHAT an administrator may change.
/// </summary>
/// <remarks>
/// <para><b>Filing type (FR-04).</b> A firm may change only the three firm columns of a filing-type row: <c>sprk_firmnameoverride</c>,
/// <c>sprk_ishidden</c> and <c>sprk_firmsuffixoverride</c>. Any other column named (the code, offices, route, kind, subtype, parent
/// rule, required links or facts, an id) is refused <see cref="IpErrorCodes.ReferenceRowProtected"/> before any read, and no route
/// creates a row. The row is read AS THE CALLER first, and then written by the application, exactly the columns the body names, conditional on
/// the version the caller read. That write belongs to the IP Administrator role: it takes the acting administrator, whom only the filter's
/// decision names. Enforced by: <c>IpFilingTypeAdministratorWriteGuardTests</c>.</para>
/// <para><b>Numbering pattern (FR-15).</b> One Dataverse environment variable, <see cref="IpNumberSettings.DefinitionSchemaName"/>,
/// holds the pattern and scope as one JSON value (task 024). The read and write are app-only (an administrator holds no right on the
/// platform tables); the pattern is validated by <see cref="IpNumberPattern.Parse"/> before anything is written, and the definition is
/// created once, on the first set. A new pattern numbers only families created afterwards: a number never changes automatically.</para>
/// <para><b>Renumber (FR-15, FR-27).</b> The new number is checked (shape, then held-by-another-row through
/// <see cref="IpReferenceNumberAllocator.HoldsAsync"/>, app-only so a row the administrator cannot read still counts), the old number is
/// appended to <c>sprk_referencenumberalias</c> (<see cref="IpReferenceNumberAllocator.AppendAlias"/>), and the number, its key copy and
/// the alias are written in ONE version-conditional PATCH AS THE CALLER. The alternate key settles a race: a refusal at the write is
/// re-read to tell a lost race (<see cref="IpErrorCodes.NumberCollision"/>) from a concurrent edit (<see cref="IpErrorCodes.ChangeConflict"/>).
/// Rights keep the numbers they were given when their family is renumbered.</para>
/// <para><b>Audit (FR-27).</b> The renumber is audited by Dataverse auditing: both tables and the three columns are audit-enabled
/// (organisation auditing is on) and the write is the administrator's own, so the audit row names the administrator, the time and the old
/// and new values. Table auditing is OFF today on <c>sprk_ipfilingtype_ref</c> and <c>environmentvariablevalue</c>, so those two changes
/// are recorded by the structured <c>[IP-ADMIN]</c> log line (acting systemuserid, record id, columns; never a name or a number)
/// until the owner enables table auditing there (notes/task-027-notes.md). Both are written by the application, so Dataverse would name the BFF.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: <see cref="IpKeyFieldChange"/> (typed change as the caller; its
/// reads, refusal mapping and version handling are reused, not copied), <see cref="IpNumberSettings"/> and
/// <see cref="IpReferenceNumberAllocator"/> (the seam task 024 left for this task). Extension: the key-field change refuses the number
/// columns by design (a number never changes after create) and the filing type is not a key-field table, so a separate admin operation
/// is the only place either change can live. Cost of doing nothing: a firm can never rename a filing type, set its numbering or fix
/// a wrong number.</para>
/// <para>ADR-010: a static class with its dependencies passed in; no DI registration. ADR-015: logs carry identifiers and codes only.</para>
/// </remarks>
internal static class IpAdminService
{
    internal const string FirmNameColumn = "sprk_firmnameoverride";
    internal const string HiddenColumn = "sprk_ishidden";
    internal const string FirmSuffixColumn = "sprk_firmsuffixoverride";

    private const string FilingTypeEntitySet = "sprk_ipfilingtype_refs";
    private const int MaxFirmNameLength = 200;
    private const int MaxFirmSuffixLength = 10;

    /// <summary>The only columns of a filing-type row a firm may change.</summary>
    internal static readonly IReadOnlyList<string> FirmColumns = [FirmNameColumn, HiddenColumn, FirmSuffixColumn];

    // ── Filing type ──────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The parsed filing-type change: which firm columns the body named, with their values (a blank name or suffix is a clear).</summary>
    internal sealed record FilingTypeChange(bool NamedName, string? Name, bool NamedHidden, bool Hidden, bool NamedSuffix, string? Suffix);

    /// <summary>
    /// The change's shape (no I/O). A body that names any column but the three firm columns is refused
    /// <see cref="IpErrorCodes.ReferenceRowProtected"/> first, whatever else is wrong with it. Pure.
    /// </summary>
    internal static (FilingTypeChange? Change, IpKeyFieldChange.ShapeRefusal? Refusal) ParseFilingTypeChange(JsonElement body)
    {
        if (body.ValueKind != JsonValueKind.Object || !body.EnumerateObject().Any())
            return (null, Invalid("The change names no firm column."));

        foreach (var property in body.EnumerateObject())
        {
            if (!FirmColumns.Contains(property.Name.Trim().ToLowerInvariant(), StringComparer.Ordinal))
            {
                return (null, new IpKeyFieldChange.ShapeRefusal(IpErrorCodes.ReferenceRowProtected,
                    $"'{property.Name}' is Spaarke reference data. A firm may change only its name, hidden flag and number suffix."));
            }
        }

        string? name = null, suffix = null;
        bool hidden = false, namedName = false, namedHidden = false, namedSuffix = false;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in body.EnumerateObject())
        {
            var column = property.Name.Trim().ToLowerInvariant();
            if (!seen.Add(column))
                return (null, Invalid($"'{property.Name}' is named twice."));

            var value = property.Value;
            switch (column)
            {
                case FirmNameColumn:
                    if (!TryText(value, MaxFirmNameLength, letterOrDigitOnly: false, out name))
                        return (null, Invalid($"'{property.Name}' must be text of at most {MaxFirmNameLength} characters, or null."));
                    namedName = true;
                    break;
                case FirmSuffixColumn:
                    if (!TryText(value, MaxFirmSuffixLength, letterOrDigitOnly: true, out suffix))
                        return (null, Invalid($"'{property.Name}' must be letters and digits only, at most {MaxFirmSuffixLength} characters, or null."));
                    namedSuffix = true;
                    break;
                default:
                    if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                        return (null, Invalid($"'{property.Name}' must be true or false."));
                    hidden = value.GetBoolean();
                    namedHidden = true;
                    break;
            }
        }

        return (new FilingTypeChange(namedName, name, namedHidden, hidden, namedSuffix, suffix), null);
    }

    /// <summary>Text or null; a blank clears (<c>null</c>). False when the value is neither, is too long, or (suffix) holds a character that is not a letter or digit.</summary>
    private static bool TryText(JsonElement value, int maxLength, bool letterOrDigitOnly, out string? text)
    {
        text = null;
        if (value.ValueKind == JsonValueKind.Null)
            return true;
        if (value.ValueKind != JsonValueKind.String)
            return false;

        var trimmed = value.GetString()!.Trim();
        if (trimmed.Length > maxLength || (letterOrDigitOnly && !trimmed.All(char.IsAsciiLetterOrDigit)))
            return false;

        text = trimmed.Length == 0 ? null : trimmed;
        return true;
    }

    /// <summary>
    /// Changes the firm columns of filing type <paramref name="id"/>: shape, then the row read as the caller (a row the caller cannot read
    /// and a missing row are one 404), then ONE version-conditional update by the application. Never creates a row. After a version conflict the stored
    /// row decides (<see cref="IpProcessingJobStore.HeldAfterConflictAsync"/>): when it holds every column written, the change is saved (204); when it
    /// does not, 409 <see cref="IpErrorCodes.ChangeConflict"/>. A row that could not be read then, and a write that got any other answer, or none, is
    /// 500 <see cref="IpErrorCodes.SaveNotConfirmed"/>.
    /// </summary>
    /// <param name="administrator">The caller, as the administrator filter decided it on this request. Not optional: there is no such write without one.</param>
    internal static async Task<IResult> ChangeFilingTypeAsync(
        Guid id, JsonElement body, IDataverseUserClient user, IGenericEntityService entities, Guid administrator, ILogger logger, string traceId, CancellationToken ct)
    {
        var (change, refusal) = ParseFilingTypeChange(body);
        if (refusal is not null)
        {
            logger.LogWarning("[IP-ADMIN] filing type {Id}: refused {Code} (actor={Actor}, traceId={TraceId})", id, refusal.Code, administrator, traceId);
            return IpKeyFieldChange.Problem(StatusCodes.Status400BadRequest, refusal.Code, $"Nothing was changed: {refusal.Detail}", traceId);
        }

        var stored = await user.GetAsync($"{FilingTypeEntitySet}({id:D})?$select=versionnumber", ct).ConfigureAwait(false);
        if (!stored.IsSuccess)
        {
            return stored.StatusCode is StatusCodes.Status403Forbidden or StatusCodes.Status404NotFound
                ? IpKeyFieldChange.NotFound(traceId)
                : IpKeyFieldChange.CallerFailure(stored, traceId);
        }

        if (stored.Body is not { ValueKind: JsonValueKind.Object } row || IpKeyFieldChange.VersionOf(row) is not { } version)
        {
            return IpKeyFieldChange.Problem(StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed,
                "The filing type could not be read, so nothing was changed.", traceId);
        }

        // An empty value is DBNull: a C# null would be left out of the update.
        var fields = new Dictionary<string, object>(StringComparer.Ordinal);
        if (change!.NamedName)
            fields[FirmNameColumn] = change.Name ?? (object)DBNull.Value;
        if (change.NamedHidden)
            fields[HiddenColumn] = change.Hidden;
        if (change.NamedSuffix)
            fields[FirmSuffixColumn] = change.Suffix ?? (object)DBNull.Value;

        var columns = string.Join(",", fields.Keys);
        ct.ThrowIfCancellationRequested();
        try
        {
            // Not the request's token: a write that was sent has its outcome logged.
            await entities.UpdateIfRowVersionMatchesAsync(
                IpNumbering.FilingTypeTable, id, version.ToString(CultureInfo.InvariantCulture), fields, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is DBConcurrencyException || SignalWriter.IsConcurrencyVersionMismatch(ex))
        {
            var held = await IpProcessingJobStore.HeldAfterConflictAsync(
                ex, entities, IpNumbering.FilingTypeTable, id, fields, TimeProvider.System, logger, "[IP-ADMIN]", traceId).ConfigureAwait(false);
            if (held is null)
                return NotConfirmed(ex);
            if (held is false)
            {
                logger.LogWarning("[IP-ADMIN] filing type {Id}: refused at the write: {Code} (actor={Actor}, traceId={TraceId})",
                    id, IpErrorCodes.ChangeConflict, administrator, traceId);
                return IpKeyFieldChange.Problem(StatusCodes.Status409Conflict, IpErrorCodes.ChangeConflict,
                    "The filing type changed while this change was being made, so nothing was changed. Reload it and try again.", traceId);
            }
        }
        catch (Exception ex)
        {
            return NotConfirmed(ex);
        }

        logger.LogInformation("[IP-ADMIN] filing type {Id}: changed {Columns} (actor={Actor}, traceId={TraceId})", id, columns, administrator, traceId);
        return Results.NoContent();

        IResult NotConfirmed(Exception failure)
        {
            logger.LogError("[IP-ADMIN] filing type {Id}: the write of {Columns} was not confirmed ({ExceptionType}) (actor={Actor}, traceId={TraceId})",
                id, columns, failure.GetType().Name, administrator, traceId);
            return IpKeyFieldChange.Problem(StatusCodes.Status500InternalServerError, IpErrorCodes.SaveNotConfirmed,
                "The change could not be confirmed. Reload the filing type to see whether it was saved before trying again.", traceId);
        }
    }

    // ── Numbering pattern ────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The app-only reads the numbering code makes, over the BFF's generic entity service (as the create path builds them).</summary>
    internal static IpNumberReads ReadsOf(IGenericEntityService entities) => new(
        (table, id, columns, ct) => entities.RetrieveAsync(table, id, columns, ct)!,
        (query, ct) => entities.RetrieveMultipleAsync(query, ct));

    /// <summary>The numbering setting a body asks for (no I/O): the pattern and scope, or the refusal. Pure.</summary>
    internal static (IpNumberPattern? Pattern, IpKeyFieldChange.ShapeRefusal? Refusal) ParseNumbering(JsonElement body)
    {
        if (body.ValueKind != JsonValueKind.Object)
            return (null, Invalid("The numbering setting must be a JSON object with a pattern and a scope."));

        string? pattern = null, scopeWord = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in body.EnumerateObject())
        {
            var name = property.Name.Trim().ToLowerInvariant();
            if (!seen.Add(name))
                return (null, Invalid($"'{property.Name}' is named twice."));
            if (name is not ("pattern" or "scope"))
                return (null, Invalid($"'{property.Name}' is not part of the numbering setting (pattern, scope)."));
            if (property.Value.ValueKind != JsonValueKind.String)
                return (null, Invalid($"'{property.Name}' must be text."));

            if (name == "pattern")
                pattern = property.Value.GetString();
            else
                scopeWord = property.Value.GetString();
        }

        if (pattern is null)
            return (null, Invalid("The numbering setting names no pattern."));

        var scope = scopeWord is null ? IpNumberPattern.DefaultScope : IpNumberPattern.ParseScope(scopeWord);
        if (scope is null)
            return (null, Invalid($"The scope '{scopeWord}' is not firm, client or type."));

        return IpNumberPattern.Parse(pattern, scope.Value, out var parsed, out var error)
            ? (parsed, null)
            : (null, Invalid(error ?? "The numbering pattern is not valid."));
    }

    /// <summary>The numbering setting as the routes return it; <paramref name="Problem"/> is set (and the others null) when the stored value does not parse.</summary>
    internal sealed record NumberingSetting(string? Pattern, string? Scope, string? Problem);

    /// <summary>The firm's numbering setting (the default when none is set): 200 with the pattern and scope.</summary>
    internal static async Task<IResult> ReadNumberingAsync(IGenericEntityService entities, ILogger logger, string traceId, CancellationToken ct)
    {
        IpNumberSettings.Result result;
        try
        {
            result = await IpNumberSettings.ReadAsync(ReadsOf(entities), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogError(ex, "[IP-ADMIN] the numbering setting could not be read (traceId={TraceId})", traceId);
            return IpKeyFieldChange.Problem(StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed,
                "The numbering setting could not be read.", traceId);
        }

        // A stored value that does not parse is reported, not hidden: families cannot be created until an administrator sets it again.
        return Results.Ok(result.Pattern is { } pattern
            ? new NumberingSetting(pattern.Text, IpNumberPattern.ScopeWord(pattern.Scope), null)
            : new NumberingSetting(null, null, result.Error));
    }

    /// <summary>
    /// Validates and stores the numbering setting: the definition is created once (first set), the value row is created or updated.
    /// App-only. The pattern applies to families created afterwards; no existing number changes.
    /// </summary>
    internal static async Task<IResult> SetNumberingAsync(
        JsonElement body, IGenericEntityService entities, Guid? actor, ILogger logger, string traceId, CancellationToken ct)
    {
        var (pattern, refusal) = ParseNumbering(body);
        if (refusal is not null)
        {
            logger.LogWarning("[IP-ADMIN] numbering setting: refused {Code} (actor={Actor}, traceId={TraceId})", refusal.Code, actor, traceId);
            return IpKeyFieldChange.Problem(StatusCodes.Status400BadRequest, refusal.Code, $"Nothing was changed: {refusal.Detail}", traceId);
        }

        var json = IpNumberSettings.ToJson(pattern!);
        try
        {
            var definitionId = await DefinitionIdAsync(entities, ct).ConfigureAwait(false) ?? await entities.CreateAsync(
                new Entity(IpNumberSettings.DefinitionTable)
                {
                    ["schemaname"] = IpNumberSettings.DefinitionSchemaName,
                    ["displayname"] = "IP family numbering",
                    ["description"] = "The firm's family reference-number pattern and scope (spaarke-ip-module-r1). Set through /api/ip/admin/numbering.",
                    ["type"] = new OptionSetValue(100000000),
                }, ct).ConfigureAwait(false);

            var values = new QueryExpression(IpNumberSettings.ValueTable) { ColumnSet = new ColumnSet(IpNumberSettings.ValueTable + "id"), TopCount = 1 };
            values.Criteria.AddCondition(IpNumberSettings.DefinitionIdColumn, ConditionOperator.Equal, definitionId);
            var existing = (await entities.RetrieveMultipleAsync(values, ct).ConfigureAwait(false))?.Entities is { Count: > 0 } rows ? rows[0] : null;
            if (existing is not null)
            {
                await entities.UpdateAsync(IpNumberSettings.ValueTable, existing.Id,
                    new Dictionary<string, object> { [IpNumberSettings.ValueColumn] = json }, ct).ConfigureAwait(false);
            }
            else
            {
                await entities.CreateAsync(new Entity(IpNumberSettings.ValueTable)
                {
                    ["schemaname"] = IpNumberSettings.DefinitionSchemaName + "_value",
                    [IpNumberSettings.ValueColumn] = json,
                    [IpNumberSettings.DefinitionIdColumn] = new EntityReference(IpNumberSettings.DefinitionTable, definitionId),
                }, ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogError(ex, "[IP-ADMIN] the numbering setting could not be stored; nothing is known to have changed (actor={Actor}, traceId={TraceId})",
                actor, traceId);
            return IpKeyFieldChange.Problem(StatusCodes.Status503ServiceUnavailable, IpErrorCodes.CheckFailed,
                "The numbering setting could not be saved. Try again in a few minutes.", traceId);
        }

        logger.LogInformation("[IP-ADMIN] numbering setting changed: scope {Scope} (actor={Actor}, traceId={TraceId})",
            IpNumberPattern.ScopeWord(pattern!.Scope), actor, traceId);
        return Results.Ok(new NumberingSetting(pattern.Text, IpNumberPattern.ScopeWord(pattern.Scope), null));
    }

    private static async Task<Guid?> DefinitionIdAsync(IGenericEntityService entities, CancellationToken ct)
    {
        var definitions = new QueryExpression(IpNumberSettings.DefinitionTable)
        {
            ColumnSet = new ColumnSet(IpNumberSettings.DefinitionIdColumn),
            TopCount = 1,
        };
        definitions.Criteria.AddCondition(IpNumberSettings.SchemaNameColumn, ConditionOperator.Equal, IpNumberSettings.DefinitionSchemaName);
        var found = await entities.RetrieveMultipleAsync(definitions, ct).ConfigureAwait(false);
        return found?.Entities is { Count: > 0 } rows ? rows[0].Id : null;
    }

    // ── Renumber ─────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>What a renumber answers: the number now held and the alias that keeps the earlier ones.</summary>
    internal sealed record RenumberResult(string ReferenceNumber, string? Alias);

    /// <summary>The number a renumber body names (no I/O), or the refusal. Pure.</summary>
    internal static (string? Number, IpKeyFieldChange.ShapeRefusal? Refusal) ParseRenumber(JsonElement body)
    {
        if (body.ValueKind != JsonValueKind.Object || !body.EnumerateObject().Any())
            return (null, Invalid("The change names no number."));

        string? number = null;
        foreach (var property in body.EnumerateObject())
        {
            if (!string.Equals(property.Name.Trim(), "number", StringComparison.OrdinalIgnoreCase) || number is not null)
                return (null, Invalid($"'{property.Name}' is not part of a renumber (number)."));
            if (property.Value.ValueKind != JsonValueKind.String)
                return (null, Invalid("The number must be text."));
            number = property.Value.GetString();
        }

        return IpReferenceNumberAllocator.SuppliedProblem(number) is { } problem
            ? (null, Invalid($"The reference number {problem}."))
            : (number!.Trim(), null);
    }

    /// <summary>
    /// Renumbers the family or right <paramref name="id"/> of <paramref name="table"/>: the old number goes to the alias and the audit
    /// (Dataverse auditing, the write being the caller's), a number another row holds is <see cref="IpErrorCodes.NumberCollision"/>.
    /// The HTTP result: 200 with the new number and the alias, or ProblemDetails with an <c>ip_</c> code.
    /// </summary>
    internal static async Task<IResult> RenumberAsync(
        string table, Guid id, JsonElement body, IDataverseUserClient user, IGenericEntityService entities, Guid? actor, ILogger logger,
        string traceId, CancellationToken ct)
    {
        if (!IpReferenceNumberAllocator.Numbers(table))
            throw new ArgumentException($"'{table}' carries no reference number.", nameof(table));

        var (number, refusal) = ParseRenumber(body);
        if (refusal is not null)
        {
            logger.LogWarning("[IP-ADMIN] {Table} {Id}: renumber refused {Code} (actor={Actor}, traceId={TraceId})", table, id, refusal.Code, actor, traceId);
            return IpKeyFieldChange.Problem(StatusCodes.Status400BadRequest, refusal.Code, $"Nothing was changed: {refusal.Detail}", traceId);
        }

        var entitySet = string.Equals(table, IpFamilyInvariant.FamilyTable, StringComparison.OrdinalIgnoreCase)
            ? IpFamilyInvariant.FamilyEntitySet
            : "sprk_iprights";
        var path = $"{entitySet}({id:D})";
        var stored = await user.GetAsync(
            $"{path}?$select={IpReferenceNumberAllocator.NumberColumn},{IpReferenceNumberAllocator.NormColumn},{IpReferenceNumberAllocator.AliasColumn},versionnumber", ct)
            .ConfigureAwait(false);
        if (!stored.IsSuccess)
        {
            return stored.StatusCode is StatusCodes.Status403Forbidden or StatusCodes.Status404NotFound
                ? IpKeyFieldChange.NotFound(traceId)
                : IpKeyFieldChange.CallerFailure(stored, traceId);
        }

        if (stored.Body is not { ValueKind: JsonValueKind.Object } row || IpKeyFieldChange.VersionOf(row) is not { } version)
        {
            return IpKeyFieldChange.Problem(StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed,
                "The record could not be read, so nothing was changed.", traceId);
        }

        var old = TextOf(row, IpReferenceNumberAllocator.NumberColumn)?.Trim();
        var storedAlias = TextOf(row, IpReferenceNumberAllocator.AliasColumn);
        if (string.Equals(old, number, StringComparison.Ordinal))
            return Results.Ok(new RenumberResult(number!, storedAlias));

        var newNorm = IpNumberPattern.Normalize(number);
        // A number that differs from the stored one only in separators or case is the SAME key: the row's own key is not a collision.
        var sameKey = string.Equals(newNorm, TextOf(row, IpReferenceNumberAllocator.NormColumn), StringComparison.Ordinal);
        if (!sameKey)
        {
            bool held;
            try
            {
                held = await IpReferenceNumberAllocator.HoldsAsync(table, newNorm, ReadsOf(entities), ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                logger.LogError(ex, "[IP-ADMIN] {Table} {Id}: the number's availability could not be checked; nothing was changed (traceId={TraceId})",
                    table, id, traceId);
                return IpKeyFieldChange.Problem(StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed,
                    "A check could not be completed, so nothing was changed.", traceId);
            }

            if (held)
            {
                logger.LogWarning("[IP-ADMIN] {Table} {Id}: renumber refused {Code} (actor={Actor}, traceId={TraceId})",
                    table, id, IpErrorCodes.NumberCollision, actor, traceId);
                return Collision(table, traceId);
            }
        }

        var alias = storedAlias;
        if (!string.IsNullOrEmpty(old))
        {
            alias = IpReferenceNumberAllocator.AppendAlias(storedAlias, old);
            if (alias is null)
            {
                return IpKeyFieldChange.Problem(StatusCodes.Status400BadRequest, IpErrorCodes.KeyChangeInvalid,
                    $"Nothing was changed: the earlier numbers would no longer fit in the alias ({IpReferenceNumberAllocator.MaxAliasLength} characters).", traceId);
            }
        }

        var patch = new JsonObject
        {
            [IpReferenceNumberAllocator.NumberColumn] = number,
            [IpReferenceNumberAllocator.NormColumn] = newNorm,
            [IpReferenceNumberAllocator.AliasColumn] = alias,
        };
        var written = await user.PatchAsync(path, patch.ToJsonString(), version, ct).ConfigureAwait(false);
        if (written.IsSuccess)
        {
            logger.LogInformation("[IP-ADMIN] {Table} {Id}: renumbered; the earlier number is kept as an alias (actor={Actor}, traceId={TraceId})",
                table, id, actor, traceId);
            return Results.Ok(new RenumberResult(number!, alias));
        }

        if (written.StatusCode == StatusCodes.Status412PreconditionFailed)
        {
            // The row's version as it is now: unchanged, the 412 was the number's key (a concurrent create or renumber took it);
            // changed, someone edited the row between the read and the write.
            var now = await user.GetAsync($"{path}?$select=versionnumber", ct).ConfigureAwait(false);
            var unchanged = now is { IsSuccess: true, Body: { ValueKind: JsonValueKind.Object } nowRow } && IpKeyFieldChange.VersionOf(nowRow) == version;
            logger.LogWarning("[IP-ADMIN] {Table} {Id}: renumber refused at the write: {Code} (traceId={TraceId})", table, id,
                unchanged ? IpErrorCodes.NumberCollision : IpErrorCodes.ChangeConflict, traceId);
            return unchanged
                ? Collision(table, traceId)
                : IpKeyFieldChange.Problem(StatusCodes.Status409Conflict, IpErrorCodes.ChangeConflict,
                    "The record changed while this change was being checked, so nothing was changed. Reload it and try again.", traceId);
        }

        logger.LogWarning("[IP-ADMIN] {Table} {Id}: the renumber write failed (status {Status}, {ErrorCode}) (traceId={TraceId})",
            table, id, written.StatusCode, written.ErrorCode, traceId);
        return written.StatusCode == StatusCodes.Status404NotFound
            ? IpKeyFieldChange.NotFound(traceId)
            : IpKeyFieldChange.CallerFailure(written, traceId);
    }

    private static IResult Collision(string table, string traceId) =>
        IpKeyFieldChange.Problem(StatusCodes.Status409Conflict, IpErrorCodes.NumberCollision,
            $"Another IP {(string.Equals(table, IpFamilyInvariant.FamilyTable, StringComparison.OrdinalIgnoreCase) ? "family" : "right")} already has that reference number, so nothing was changed.",
            traceId);

    private static string? TextOf(JsonElement row, string column) =>
        row.TryGetProperty(column, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static IpKeyFieldChange.ShapeRefusal Invalid(string detail) => new(IpErrorCodes.KeyChangeInvalid, detail);
}
