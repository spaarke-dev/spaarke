using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Decisions;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Documents;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Records;
using Sprk.Bff.Api.Services.Signals;

namespace Sprk.Bff.Api.Api.Mcp.LegalOperations.Records;

// =====================================================================================================================
// spaarkeai-mcp-bff-api-r3 task 025 (spec FR-05, NFR-02, NFR-05; ADR-015, ADR-028 A10, ADR-044).
//
// PLACEMENT JUSTIFICATION (CLAUDE.md section 10; .claude/constraints/bff-extensions.md; spec "Placement & New Components"). A thin,
// read-only, app-only MCP adapter inside the BFF on the existing /mcp/legal-operations host, over the caller's own Dataverse read
// (IDataverseUserClient): no package, no DI registration (found by [McpArea]), no background work, no AI-internal type, no write.
//
// COMPONENT JUSTIFICATION (CLAUDE.md section 11).
//   Existing: SearchDecisionLookupTool / DecisionLookupSearch (a plan-driven caller-read candidate search: it takes its table and scope
//     from a Signal's decision plan, so it has no record-type/field entry); RecordFieldSets (task 010: the lookup target and search
//     columns per field); PlanAndLookupToolSupport (app-only Meta, no-caller guard).
//   Extension: the plan-driven entry of DecisionLookupSearch is NOT generalised (notes/decisions.md "Task 025", FR-05c): its one public
//     entry takes a Signal id and is wired to the plan, so the plan-driven contract and its tests stay untouched. What the two searches
//     do the same is ONE implementation, in DecisionLookupSearch and called from both: the escaping (Literal), the limits, and the
//     caller read with its outcome mapping and row reader (ReadAsCallerAsync, ReadCandidates). This file holds only what is field-driven:
//     the path builder over RecordFieldSets and the target map; no authorization logic and no read logic is copied (a caller read is the check).
//   Cost of doing nothing: the record-create widget's IDataService adapter (task 029) and update_record's lookup resolution (task 042)
//     have no data source for Matter Type, Practice Area, Project Type and Assigned To (FR-04, FR-05, FR-10).
//
// REUSED BY TASK 042 (update): <see cref="SearchAsync"/> resolves a field's choices as the caller. Keep it internal.
// =====================================================================================================================

/// <summary>
/// <c>spaarke_search_record_lookup</c> (FR-05): the app-only, read-only search the record-create widget's lookup fields run. It takes
/// <c>(recordType, field, query)</c> and returns at most <see cref="DecisionLookupSearch.MaxResults"/> candidates (id, name, and the
/// email of a contact) from the ONE target table and columns <see cref="RecordFieldSets"/> names for that field, read AS THE CALLER.
/// </summary>
/// <remarks>
/// <para><b>As the caller (ADR-028 A10).</b> The only Dataverse client the tool holds is <see cref="IDataverseUserClient"/>, so Dataverse
/// applies the caller's row and field security: a row the caller cannot read (another business unit) never appears. No caller is
/// <c>UserContextRequired</c> before any read; nothing falls back to an app-only client. Only active rows (<c>statecode eq 0</c>) are asked for.</para>
/// <para><b>Closed.</b> A field that is not a lookup of the record's field set (a text field, the read-only Number, an assignee Copilot may
/// not change), an unknown record type or no field is <c>record.field_not_lookup</c> and runs no query. The query text is trimmed, refused
/// above <see cref="DecisionLookupSearch.MaxQueryLength"/> characters (no query) and escaped as <see cref="DecisionLookupSearch.Literal"/>
/// escapes it (<c>LIKE</c> wildcards bracket-escaped, quotes doubled, URL-encoded).</para>
/// <para><b>Never model-visible (FR-05d).</b> <c>_meta.ui.visibility = ["app"]</c>; it is also on <see cref="McpToolAuthorization.AppOnlyTools"/>,
/// so startup refuses it if declared otherwise. The summary line is a count only; logs carry the tool name, outcome or reason code,
/// candidate count, latency and correlation id, never the query or a name (NFR-05).</para>
/// </remarks>
[McpArea(McpEndpoints.LegalOperationsArea)]
[Authorize]
internal sealed class SearchRecordLookupTool : McpToolDefinition
{
    internal const string ToolName = "spaarke_search_record_lookup";

    internal const string RecordTypeArgument = "recordType";
    internal const string FieldArgument = "field";
    internal const string QueryArgument = "query";

    /// <summary><c>reasonCode</c> of a field that is not a lookup of the record's field set (or an unknown record type): no query was run.</summary>
    internal const string FieldNotLookupReasonCode = "record.field_not_lookup";

    /// <summary>The longest candidate name or email a row carries, as JSON bytes (25 rows at 400 + 400 stay far under 64 KiB, NFR-02).</summary>
    internal const int ValueBytes = 400;

    /// <summary>The description the host reads (at most 1,024 characters, "use for / not for").</summary>
    internal const string Description =
        "Use for: finding the value to pick for a lookup field of a Spaarke matter or project (Matter Type or Project Type, Practice Area, "
        + "Assigned To) while the Spaarke record window is open. Returns at most 25 candidates (id, name and, for Assigned To, email) read as "
        + "the signed-in user, from the one table that field points at, so a value the user cannot read never appears. recordType is matter or "
        + "project; field is the field's label (for example Practice Area); query is the text typed so far, at most 100 characters (Assigned To "
        + "needs at least 2). Not for: general record search (use spaarke_find_records), reading a record (use spaarke_show_record) or changing "
        + "one. Called by the Spaarke record widget, not by the model.";

    private static readonly JsonElement InputSchema = JsonSerializer.SerializeToElement(new JsonObject
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            [RecordTypeArgument] = new JsonObject
            {
                ["type"] = "string",
                ["description"] = "The kind of record: matter or project.",
            },
            [FieldArgument] = new JsonObject
            {
                ["type"] = "string",
                ["description"] = "The lookup field's label, for example Practice Area or Assigned To.",
            },
            [QueryArgument] = new JsonObject
            {
                ["type"] = "string",
                ["maxLength"] = DecisionLookupSearch.MaxQueryLength,
                ["description"] = "The text typed so far; at most 100 characters. May be empty for a list field.",
            },
        },
        ["required"] = new JsonArray(RecordTypeArgument, FieldArgument),
        ["additionalProperties"] = false,
    });

    /// <summary>The closed set of lookup targets <see cref="RecordFieldSets"/> names: table, its entity set and its id column.</summary>
    private static readonly IReadOnlyDictionary<string, (string EntitySet, string IdColumn)> Targets =
        new Dictionary<string, (string, string)>(StringComparer.Ordinal)
        {
            ["contact"] = ("contacts", "contactid"),
            ["sprk_mattertype_ref"] = ("sprk_mattertype_refs", "sprk_mattertype_refid"),
            ["sprk_practicearea_ref"] = ("sprk_practicearea_refs", "sprk_practicearea_refid"),
            ["sprk_projecttype_ref"] = ("sprk_projecttype_refs", "sprk_projecttype_refid"),
        };

    private const string ContactEntity = "contact";
    private const string ContactEmailColumn = "emailaddress1";

    public override McpServerTool Create(IServiceProvider services)
    {
        var tool = McpServerTool.Create(
            HandleAsync,
            new McpServerToolCreateOptions
            {
                Services = services,
                Name = ToolName,
                Title = "Search a record lookup",
                Description = Description,
                ReadOnly = true,
                Idempotent = true,
                Destructive = false,
                OpenWorld = false,
                Meta = PlanAndLookupToolSupport.AppOnlyMeta(),
            });

        // The input schema is stated, not inferred; the handler reads the raw arguments against the same closed set.
        tool.ProtocolTool.InputSchema = InputSchema;
        return tool;
    }

    /// <summary>The handler the SDK binds: <see cref="RunAsync"/> inside the one per-call telemetry line (NFR-05; rows = the candidate count).</summary>
    internal static Task<CallToolResult> HandleAsync(
        RequestContext<CallToolRequestParams> request,
        IHttpContextAccessor accessor,
        IDataverseUserClient user,
        TimeProvider time,
        ILogger<SearchRecordLookupTool> logger,
        CancellationToken cancellationToken) =>
        DecisionToolCall.LogAroundAsync(
            logger, time, ToolName, accessor.HttpContext,
            () => RunAsync(request.Params?.Arguments, accessor.HttpContext, user, logger, cancellationToken),
            result => result.StructuredContent is { ValueKind: JsonValueKind.Object } body
                      && body.TryGetProperty("candidates", out var candidates)
                      && candidates.ValueKind == JsonValueKind.Array
                ? candidates.GetArrayLength()
                : 0);

    internal static async Task<CallToolResult> RunAsync(
        IDictionary<string, JsonElement>? arguments,
        HttpContext? http,
        IDataverseUserClient user,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        // ADR-028 A10: no caller, no read. Checked before anything else with the test every tool applies.
        if (!PlanAndLookupToolSupport.HasCaller(http))
        {
            return DocumentToolSupport.Failure(DocumentToolSupport.UserContextRequired, http);
        }

        if (!TryReadArguments(arguments, http, out var recordType, out var fieldText, out var query, out var argumentError))
        {
            return argumentError!;
        }

        if (ResolveLookup(recordType, fieldText) is not { } found)
        {
            return DocumentToolSupport.Failure(FieldNotLookup(recordType), http);
        }

        if (query.Length > DecisionLookupSearch.MaxQueryLength)
        {
            return DocumentToolSupport.InvalidArgument(
                $"'{QueryArgument}' is too long: send at most {DecisionLookupSearch.MaxQueryLength} characters.", http);
        }

        var outcome = await SearchAsync(user, found.Set, found.Field, query, logger, cancellationToken);
        if (outcome.Error is { } error)
        {
            return DocumentToolSupport.Failure(error, http);
        }

        return PlanAndLookupToolSupport.Success(
            $"{outcome.Candidates.Count} candidate(s) found.",
            new LookupBody(
                found.Set.RecordType, found.Field.Key, found.Field.Label, found.Field.Lookup!.TargetEntity, outcome.IdColumn, outcome.NameColumn,
                outcome.TooShort, outcome.MinQueryLength, outcome.Truncated, outcome.Candidates));
    }

    /// <summary>
    /// <c>structuredContent</c> of <c>spaarke_search_record_lookup</c>: which field was searched, the table columns that identify a candidate
    /// (so an adapter holds no second copy of the target map), the candidates, and two flags a widget needs to tell "nothing found" from
    /// "type more" (<see cref="TooShort"/>, with <see cref="MinQueryLength"/>) and "there are more than shown" (<see cref="Truncated"/>).
    /// </summary>
    internal sealed record LookupBody(
        string RecordType, string Field, string Label, string Entity, string IdColumn, string NameColumn,
        bool TooShort, int MinQueryLength, bool Truncated, IReadOnlyList<DecisionLookupCandidate> Candidates);

    /// <summary>What <see cref="SearchAsync(IDataverseUserClient, RecordFieldSet, RecordField, string, ILogger, CancellationToken)"/> decided.</summary>
    internal sealed record LookupOutcome(
        IReadOnlyList<DecisionLookupCandidate> Candidates, McpToolError? Error, string IdColumn = "", string NameColumn = "",
        bool TooShort = false, int MinQueryLength = 0, bool Truncated = false)
    {
        internal static LookupOutcome Failed(McpToolError error) => new([], error);
    }

    private static readonly McpToolError Unavailable = new(
        RecordToolSupport.UnavailableReasonCode, "The choices could not be read right now. Try again shortly.", StatusCodes.Status503ServiceUnavailable);

    /// <summary>
    /// Dataverse refused the caller's read of the target table (403). Same <c>reasonCode</c> as any unreadable list, but its own text and
    /// status: retrying will not help, and the message says so. No list, partial or empty, is returned with it.
    /// </summary>
    private static readonly McpToolError NoAccess = new(
        RecordToolSupport.UnavailableReasonCode,
        "You do not have access to these choices, so they cannot be listed. Ask your Spaarke administrator for access.",
        StatusCodes.Status403Forbidden);

    /// <summary>
    /// The field the words name, when it is a lookup of the record's field set that Copilot may offer: <paramref name="field"/> is the
    /// field's key (<c>type</c>, <c>practiceArea</c>, <c>assignedTo</c>), its label or one of its synonyms, matched as
    /// <see cref="RecordFieldSets.Resolve"/> matches (exact, case and spacing ignored). Null for an unknown record type, an unknown or empty
    /// field, a field with no lookup (Title, Description, Number) and a field Copilot never changes (an attorney, a law firm).
    /// </summary>
    internal static (RecordFieldSet Set, RecordField Field)? ResolveLookup(string? recordType, string? field)
    {
        if (RecordFieldSets.Get(recordType) is not { } set)
        {
            return null;
        }

        var key = field?.Trim() ?? string.Empty;
        var match = set.Fields.FirstOrDefault(f => string.Equals(f.Key, key, StringComparison.OrdinalIgnoreCase));
        if (match is null && RecordFieldSets.Resolve(recordType, field) is { Outcome: RecordFieldOutcome.Editable, Field: { } resolved })
        {
            match = resolved;
        }

        return match is { Editable: true, Lookup: not null } ? (set, match) : null;
    }

    private static McpToolError FieldNotLookup(string recordType)
    {
        var set = RecordFieldSets.Get(recordType);
        var message = set is null
            ? $"'{RecordTypeArgument}' must be 'matter' or 'project'."
            : $"That field is not a lookup field. The lookup fields of a {set.RecordType} are: "
              + string.Join(", ", set.EditableFields.Where(f => f.Lookup is not null).Select(f => f.Label)) + ".";
        return new McpToolError(FieldNotLookupReasonCode, message, StatusCodes.Status400BadRequest);
    }

    /// <summary>
    /// Reads <c>recordType</c> and <c>field</c> (text, both present), and <c>query</c> (text or absent, trimmed; absent is empty), and nothing
    /// else. The tool's schema says <c>additionalProperties: false</c>; this is what makes it true.
    /// </summary>
    private static bool TryReadArguments(
        IDictionary<string, JsonElement>? arguments, HttpContext? http,
        out string recordType, out string field, out string query, out CallToolResult? error)
    {
        recordType = field = query = string.Empty;
        error = null;
        var fix = $"{ToolName} takes these arguments, all text: {RecordTypeArgument}, {FieldArgument}, and optionally {QueryArgument}. Send the call again with just those.";
        if (arguments is null
            || arguments.Keys.Any(k => k is not (RecordTypeArgument or FieldArgument or QueryArgument))
            || !TryText(arguments, RecordTypeArgument, required: true, out recordType)
            || !TryText(arguments, FieldArgument, required: true, out field)
            || !TryText(arguments, QueryArgument, required: false, out query))
        {
            error = DocumentToolSupport.InvalidArgument(fix, http);
            return false;
        }

        return true;
    }

    private static bool TryText(IDictionary<string, JsonElement> arguments, string name, bool required, out string value)
    {
        value = string.Empty;
        if (!arguments.TryGetValue(name, out var element) || element.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return !required;
        }

        if (element.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        value = element.GetString()!.Trim();
        return true;
    }

    // ---- the search ------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The candidates of <paramref name="field"/> matching <paramref name="query"/> (already trimmed and within the length limit), read AS THE
    /// CALLER from the one table and columns <see cref="RecordFieldSets"/> names for the field. A contact search shorter than
    /// <see cref="DecisionLookupSearch.MinQueryLength"/> reads nothing and answers an empty list flagged <c>TooShort</c>; a reference
    /// table lists its first rows by name for an empty query. One row more than <see cref="DecisionLookupSearch.MaxResults"/> is asked for, so
    /// a cut list is flagged <c>Truncated</c>. A fault, a refused or malformed read is an error, never a partial list.
    /// </summary>
    internal static async Task<LookupOutcome> SearchAsync(
        IDataverseUserClient user, RecordFieldSet set, RecordField field, string query, ILogger logger, CancellationToken cancellationToken)
    {
        if (field.Lookup is not { } lookup || !Targets.TryGetValue(lookup.TargetEntity, out var target) || lookup.SearchColumns.Count == 0)
        {
            // A field-set lookup this tool has no table entry for: fail closed rather than guess a table or column.
            logger.LogError("Record lookup has no target entry for a field of the {RecordType} field set.", set.RecordType);
            return LookupOutcome.Failed(Unavailable);
        }

        var isContact = lookup.TargetEntity == ContactEntity;
        var nameColumn = lookup.SearchColumns[0];
        var minQueryLength = isContact ? DecisionLookupSearch.MinQueryLength : 0;
        if (query.Length < minQueryLength)
        {
            return new LookupOutcome([], null, target.IdColumn, nameColumn, TooShort: true, MinQueryLength: minQueryLength);
        }

        var columns = new DecisionLookupSearch.LookupColumns(
            target.IdColumn, nameColumn, isContact ? ContactEmailColumn : null, field.Label, ValueBytes);
        var read = await DecisionLookupSearch.ReadAsCallerAsync(
            user, PathFor(target, lookup, isContact, query), lookup.TargetEntity, columns, logger, cancellationToken);

        return read.Kind switch
        {
            DecisionLookupSearch.CallerReadKind.Candidates =>
                new LookupOutcome(read.Candidates, null, target.IdColumn, nameColumn, MinQueryLength: minQueryLength, Truncated: read.HasMore),
            DecisionLookupSearch.CallerReadKind.UserContextRequired => LookupOutcome.Failed(DocumentToolSupport.UserContextRequired),
            DecisionLookupSearch.CallerReadKind.Forbidden => LookupOutcome.Failed(NoAccess),
            _ => LookupOutcome.Failed(Unavailable),
        };
    }

    /// <summary>What <see cref="VerifyPickAsync"/> decided about one picked row.</summary>
    internal enum PickCheck
    {
        /// <summary>The caller read the row in the field's target table and it is active.</summary>
        Verified,

        /// <summary>The row is not there, not readable by the caller (403/404) or not active: it cannot be written.</summary>
        NotAvailable,

        /// <summary>No signed-in caller (the client's own refusal; nothing falls back to app-only).</summary>
        UserContextRequired,

        /// <summary>The read could not be answered (any other failure, or a body with no state).</summary>
        Unavailable,
    }

    /// <summary>
    /// spaarkeai-mcp-bff-api-r3 task 043: re-checks one picked lookup row before it is written, AS THE CALLER. A keyed read of
    /// <paramref name="id"/> in the ONE target table <see cref="RecordFieldSets"/> names for <paramref name="field"/> (through
    /// <see cref="Targets"/>, so no second copy of the table map), selecting its id and <c>statecode</c>: verified only when the caller can
    /// read it and it is active (<c>statecode</c> 0), as the search offers only active rows. A pick the card sends is never trusted on its own.
    /// </summary>
    internal static async Task<PickCheck> VerifyPickAsync(
        IDataverseUserClient user, RecordFieldSet set, RecordField field, Guid id, ILogger logger, CancellationToken cancellationToken)
    {
        if (field.Lookup is not { } lookup || !Targets.TryGetValue(lookup.TargetEntity, out var target))
        {
            logger.LogError("Record lookup pick check has no target entry for a field of the {RecordType} field set.", set.RecordType);
            return PickCheck.Unavailable;
        }

        DataverseUserResponse response;
        try
        {
            response = await user.GetAsync($"{target.EntitySet}({id:D})?$select={target.IdColumn},statecode", cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogError("Record lookup pick check failed ({ExceptionType}).", ex.GetType().Name);
            return PickCheck.Unavailable;
        }

        if (!response.IsSuccess)
        {
            return response.ErrorCode == DataverseUserClientErrorCodes.UserContextRequired
                ? PickCheck.UserContextRequired
                : response.StatusCode is StatusCodes.Status403Forbidden or StatusCodes.Status404NotFound
                    ? PickCheck.NotAvailable
                    : PickCheck.Unavailable;
        }

        return response.Body is { ValueKind: JsonValueKind.Object } body
               && body.TryGetProperty("statecode", out var state) && state.ValueKind == JsonValueKind.Number && state.TryGetInt32(out var code)
            ? code == 0 ? PickCheck.Verified : PickCheck.NotAvailable
            : PickCheck.Unavailable;
    }

    /// <summary>
    /// The caller read: the target's active rows (<c>statecode eq 0</c>) whose search columns contain the escaped text, by name, capped at
    /// <see cref="DecisionLookupSearch.MaxResults"/> plus one row (to tell a cut list). Built here and only here; the table and columns come
    /// from <see cref="RecordFieldSets"/>.
    /// </summary>
    internal static string PathFor((string EntitySet, string IdColumn) target, RecordFieldLookup lookup, bool isContact, string query)
    {
        var nameColumn = lookup.SearchColumns[0];
        var select = $"{target.IdColumn},{nameColumn}" + (isContact ? "," + ContactEmailColumn : string.Empty);
        var filter = "statecode eq 0";
        if (query.Length > 0)
        {
            var literal = DecisionLookupSearch.Literal(query);
            filter += " and (" + string.Join(" or ", lookup.SearchColumns.Select(c => $"contains({c},'{literal}')")) + ")";
        }

        return $"{target.EntitySet}?$select={select}&$filter={filter}&$orderby={nameColumn} asc&$top={DecisionLookupSearch.MaxResults + 1}";
    }
}
