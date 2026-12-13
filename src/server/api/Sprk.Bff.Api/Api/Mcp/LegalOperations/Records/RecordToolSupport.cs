using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using ModelContextProtocol.Protocol;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Api.FieldMappings;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Decisions;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Documents;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Search;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Models.Ai.RecordSearch;
using Sprk.Bff.Api.Models.Ai.SemanticSearch;
using Sprk.Bff.Api.Services.Dataverse.FieldMapping;
using Sprk.Bff.Api.Services.Records;
using Sprk.Bff.Api.Services.Signals;

namespace Sprk.Bff.Api.Api.Mcp.LegalOperations.Records;

// =====================================================================================================================
// spaarkeai-mcp-bff-api-r3 task 012 (spec FR-07, FR-08, NFR-02, NFR-05, NFR-07; ADR-015, ADR-028 A10, ADR-044).
//
// PLACEMENT JUSTIFICATION (CLAUDE.md section 10; .claude/constraints/bff-extensions.md; spec "Placement & New Components"). A static,
// state-free support class for the two record tools on the existing /mcp/legal-operations host: no package, no DI registration (the
// tools are found by [McpArea]; the services they need are already registered), no background work, no AI-internal type, no write.
//
// COMPONENT JUSTIFICATION (CLAUDE.md section 11).
//   Existing: RecordSearchAuthorizationFilter.SearchRecordsAsCallerAsync (the caller record search spaarke_find_records runs),
//     RecordRouteAccessAuthorizationFilter.DecideRouteRecordAsync (Read on one record by id, as the caller), IDataverseUserClient
//     (the caller's own Dataverse read), FieldMappingPushLookups.AttributeMetadataPath + FieldSecuredSourceRule.CountsAsSecured (the
//     caller-read IsSecured catalog), RecordFieldSets (task 010: the card's fields).
//   Extension: this class IS the extension: it calls each of them and adds only what none has: "id | number | title -> exactly one
//     record", the card's field projection over RecordFieldSets, and the field-security omission rule. It copies no authorization check.
//   Cost of doing nothing: "show matter X" has no resolver, spaarke_get_record_card has no data source, and task 042 (update) would
//     write its own resolver and could resolve a different record for the same words.
//
// REUSED BY TASK 042 (update): <see cref="ResolveAsync"/> resolves what the user named to one record the caller may read;
// <see cref="ReadCardAsync"/> reads its Copilot field set (values, row version) as the caller. Keep both internal.
// =====================================================================================================================

/// <summary>
/// What <see cref="ShowRecordTool"/> and <see cref="GetRecordCardTool"/> share (spaarkeai-mcp-bff-api-r3 task 012, FR-07, FR-08): the
/// closed argument checks, the resolver (<c>id | number | title</c> to exactly one caller-readable record, or at most
/// <see cref="MaxCandidates"/> candidates), the card read over <see cref="RecordFieldSets"/>, and the reason codes.
/// </summary>
internal static class RecordToolSupport
{
    internal const string RecordTypeArgument = "recordType";
    internal const string RecordArgument = "record";
    internal const string RecordIdArgument = "recordId";

    /// <summary>The longest <c>record</c> text accepted: the record search route's own query limit.</summary>
    internal const int MaxRecordTextLength = RecordSearchRequest.MaxQueryLength;

    /// <summary>The most candidates an ambiguous answer lists.</summary>
    internal const int MaxCandidates = 5;

    /// <summary>How many search hits are read to find an exact number or title (the route's own default page, twice).</summary>
    internal const int SearchPageSize = 20;

    /// <summary><c>reasonCode</c> of a record that does not exist or that the caller may not read: one answer for both (NFR-07, ADR-028 A10).</summary>
    internal const string NotFoundReasonCode = "record.not_found";

    /// <summary><c>reasonCode</c> of a number or title that more than one record matches.</summary>
    internal const string AmbiguousReasonCode = "record.ambiguous";

    /// <summary><c>reasonCode</c> of a read that could not be answered (a Dataverse fault): "could not answer", never "no such record".</summary>
    internal const string UnavailableReasonCode = "record.unavailable";

    /// <summary>The 64 KiB result limit (NFR-02), in bytes of the result's JSON.</summary>
    internal const int ResultLimitBytes = 64 * 1024;

    /// <summary>The longest Description the card carries, as JSON bytes (a Dataverse memo can hold far more; the card is a summary).</summary>
    internal const int DescriptionBytes = 24_000;

    /// <summary>The longest value of any other card field, as JSON bytes.</summary>
    internal const int ValueBytes = 600;

    /// <summary>The longest candidate title the ambiguous answer lists, in characters.</summary>
    private const int CandidateTitleChars = 150;

    private static readonly Regex EtagVersion = new(@"^(?:W/)?""(?<v>\d+)""$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>THE not-found: the same words, code and status for a record that is absent and one the caller may not read (no oracle).</summary>
    internal static McpToolError NotFound { get; } = new(
        NotFoundReasonCode, "No matching matter or project was found. To search by name, party or topic, use spaarke_find_records.",
        StatusCodes.Status404NotFound);

    /// <summary>A Dataverse fault: fixed text, no exception text (ADR-015).</summary>
    internal static McpToolError Unavailable { get; } = new(
        UnavailableReasonCode, "The record could not be read right now. Try again shortly.", StatusCodes.Status503ServiceUnavailable);

    // ---- arguments -------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The record type and the second argument (<paramref name="secondArgument"/>: <c>record</c> or <c>recordId</c>) of a call: both
    /// non-empty text, nothing else sent, the type one of <c>matter</c> or <c>project</c>, the text within
    /// <see cref="MaxRecordTextLength"/>. Otherwise an error result that says how to fix the call (names arguments only).
    /// </summary>
    internal static bool TryReadArguments(
        IDictionary<string, JsonElement>? arguments, string toolName, string secondArgument, HttpContext? http,
        out RecordFieldSet set, out string second, out CallToolResult? error)
    {
        set = null!;
        second = string.Empty;
        if (!DocumentToolSupport.TryReadStringArguments(arguments, toolName, [RecordTypeArgument, secondArgument], http, out var values, out error))
        {
            return false;
        }

        if (RecordFieldSets.Get(values[0]) is not { } found)
        {
            error = DocumentToolSupport.InvalidArgument($"'{RecordTypeArgument}' must be 'matter' or 'project'.", http);
            return false;
        }

        if (values[1].Length > MaxRecordTextLength)
        {
            error = DocumentToolSupport.InvalidArgument(
                $"'{secondArgument}' is too long: send at most {MaxRecordTextLength} characters.", http);
            return false;
        }

        set = found;
        second = values[1];
        return true;
    }

    /// <summary>An ADR-044 id: a bare lowercase GUID, <c>null</c> when <paramref name="text"/> is not one (or is the empty GUID).</summary>
    internal static Guid? TryReadId(string text) =>
        Guid.TryParse(text.Trim(), out var id) && id != Guid.Empty ? id : null;

    // ---- resolver --------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// What a person named, resolved to exactly one record the caller may read: <see cref="RecordId"/> when it resolved, otherwise
    /// <see cref="Error"/> (not found, ambiguous with at most <see cref="MaxCandidates"/> candidates, a refused search) or
    /// <see cref="Fault"/> (could not answer; never an empty answer).
    /// </summary>
    internal sealed record RecordResolution(Guid RecordId, McpToolError? Error, Exception? Fault)
    {
        internal bool Resolved => Error is null && Fault is null;
    }

    /// <summary>One candidate of an ambiguous answer: number and title only (FR-07a).</summary>
    internal sealed record RecordCandidate(string? Number, string Title);

    /// <summary>
    /// Resolves <paramref name="record"/> (an id, a number or an exact title) to the one <paramref name="set"/> record the caller may read.
    /// An id is decided by the caller's own Read right on the record (<see cref="RecordRouteAccessAuthorizationFilter.DecideRouteRecordAsync"/>,
    /// the decision of the record routes). A number or title is looked up by the caller record search
    /// (<see cref="RecordSearchAuthorizationFilter.SearchRecordsAsCallerAsync(HttpContext?, RecordSearchRequest?, CancellationToken)"/>, the
    /// decision of <c>spaarke_find_records</c>: every returned record is checked as the caller) and matched EXACTLY (case and spacing
    /// ignored; the number against the record's reference numbers, the title against its name). No fuzzy match is ever taken as the record.
    /// A record the caller cannot read, in either path, is the same <see cref="NotFound"/> as one that does not exist.
    /// </summary>
    internal static async Task<RecordResolution> ResolveAsync(
        HttpContext http, CallerRecordAccessProbe probe, RecordFieldSet set, string record, ILogger logger, CancellationToken cancellationToken)
    {
        if (TryReadId(record) is { } id)
        {
            return await ResolveIdAsync(http, probe, set, id, logger, cancellationToken);
        }

        var request = new RecordSearchRequest
        {
            Query = record,
            RecordTypes = [set.Table],
            // Keyword ranking: the match is exact (number or title), so the semantic reranker must not push it out of the page.
            Options = new RecordSearchOptions { Limit = SearchPageSize, Offset = 0, PreferKeywordRanking = true },
        };

        RecordSearchAccess access;
        try
        {
            access = await RecordSearchAuthorizationFilter.SearchRecordsAsCallerAsync(http, request, cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            return new RecordResolution(Guid.Empty, null, ex);
        }

        if (access is not { Outcome: RecordSearchAccessOutcome.Allowed, Response: { } response })
        {
            return new RecordResolution(Guid.Empty, SearchToolSupport.ErrorOf(access), null);
        }

        // GitHub #3701, as spaarke_find_records: a record check that did not run withheld some rows, and a withheld row may have been the
        // match (or a second exact match). It is decided once, below, after the exact matches are counted.
        var withheld = response.Metadata.Warnings?.Any(w => w.Code == SearchWarningCode.AccessCheckUnavailable) == true;

        var wanted = RecordFieldSets.Normalize(record);
        var exact = response.Results
            .Where(r => string.Equals(r.RecordType, set.Table, StringComparison.Ordinal)
                        && TryReadId(r.RecordId) is not null
                        && (RecordFieldSets.Normalize(r.RecordName) == wanted
                            || (r.ReferenceNumbers?.Any(n => RecordFieldSets.Normalize(n) == wanted) ?? false)))
            .DistinctBy(r => TryReadId(r.RecordId))
            .ToList();

        // Two readable exact matches are ambiguous whatever else was withheld; with at most one, a withheld row could change the answer
        // ("not found" or "exactly one"), so the answer is "could not check", never a guess.
        if (withheld && exact.Count <= 1)
        {
            return new RecordResolution(Guid.Empty, FindRecordsTool.AccessCheckUnavailable, null);
        }

        if (exact.Count == 0)
        {
            return new RecordResolution(Guid.Empty, NotFound, null);
        }

        if (exact.Count > 1)
        {
            return new RecordResolution(Guid.Empty, AmbiguousError(set, [.. exact.Take(MaxCandidates).Select(CandidateOf)]), null);
        }

        return new RecordResolution(TryReadId(exact[0].RecordId)!.Value, null, null);
    }

    private static async Task<RecordResolution> ResolveIdAsync(
        HttpContext http, CallerRecordAccessProbe probe, RecordFieldSet set, Guid id, ILogger logger, CancellationToken cancellationToken)
    {
        if (!EntityAccessFilter.TryResolveEntitySet(set.Table, out var entitySet))
        {
            return new RecordResolution(Guid.Empty, NotFound, null);
        }

        // The decision of the record routes: Read on the record as the caller. An absent record, an unreadable one and a probe fault are
        // one answer (the decision itself fails closed); nothing here asks again or falls back to an app-only read.
        var decision = await RecordRouteAccessAuthorizationFilter.DecideRouteRecordAsync(
            http, probe, "read", entitySet, id, logger, cancellationToken);
        return decision.Access == RecordRouteAccessAuthorizationFilter.RouteRecordAccess.Allowed
            ? new RecordResolution(id, null, null)
            : new RecordResolution(Guid.Empty, NotFound, null);
    }

    private static RecordCandidate CandidateOf(RecordSearchResult result) =>
        new(
            SearchToolSupport.CleanText(result.ReferenceNumbers?.FirstOrDefault(), SearchToolSupport.ReferenceNumberChars),
            SearchToolSupport.CleanText(result.RecordName, CandidateTitleChars) ?? string.Empty);

    /// <summary>
    /// The ambiguous answer: number and title of each candidate (at most <see cref="MaxCandidates"/>), as text and as <c>partial.candidates</c>;
    /// no id and no card. The records are ones the caller may read (the search checked each), and FR-07a asks for exactly these two facts.
    /// </summary>
    private static McpToolError AmbiguousError(RecordFieldSet set, IReadOnlyList<RecordCandidate> candidates)
    {
        var lines = candidates.Select(c => $"- {(c.Number is null ? string.Empty : McpText.SingleLine(c.Number) + ": ")}{McpText.SingleLine(c.Title)}");
        var message =
            $"More than one {set.RecordType} matches. Ask the user which one, then call spaarke_show_record again with its number:\n"
            + string.Join("\n", lines);
        return new McpToolError(AmbiguousReasonCode, message, StatusCodes.Status409Conflict, new { candidates });
    }

    // ---- the card read ---------------------------------------------------------------------------------------------------------------

    /// <summary>How <see cref="ReadCardAsync"/> ended.</summary>
    internal enum CardReadOutcome
    {
        /// <summary>The caller read the record.</summary>
        Read,

        /// <summary>The caller's read answered "no such record" or "not yours" (403/404): one answer.</summary>
        NotFound,

        /// <summary>No signed-in caller (the client's own refusal; nothing falls back to app-only).</summary>
        UserContextRequired,

        /// <summary>The read could not be answered (any other failure).</summary>
        Fault,
    }

    /// <summary>One field of a card: its stable key and label, whether Copilot may change it, its text, and for a lookup the target id.</summary>
    internal sealed record CardField(string Key, string Label, bool Editable, string? Value, string? Id, bool Truncated);

    /// <summary>The card as the caller read it: the readable fields in field-set order, and the row version (as text).</summary>
    internal sealed record CardRead(CardReadOutcome Outcome, IReadOnlyList<CardField> Fields, string? RowVersion)
    {
        internal static CardRead Failed(CardReadOutcome outcome) => new(outcome, [], null);
    }

    /// <summary>
    /// Reads <paramref name="keys"/> (every field of the set when null) of one record AS THE CALLER (<see cref="IDataverseUserClient"/>: Dataverse
    /// applies the caller's security, row and field level), projected over <see cref="RecordFieldSets"/> only. The record's access was decided
    /// first by <see cref="ResolveAsync"/>; this read never falls back to an app-only client.
    /// <para><b>Field-level security (NFR-07).</b> Dataverse answers a field the caller cannot read as a null (or leaves it out). A field that
    /// is absent is omitted. A field that is null is kept as empty ("not set") ONLY when the table's attribute metadata, read as the caller,
    /// says the column is explicitly not secured; a secured, unlisted or unreadable-catalog answer omits it (fail closed), because a hidden
    /// value and a blank one look the same. The catalog is read only when some field is null.</para>
    /// <para>A lookup is its display text (the caller's formatted value) plus the target id; a long value is cut at a byte budget and flagged.</para>
    /// </summary>
    internal static async Task<CardRead> ReadCardAsync(
        IDataverseUserClient user, RecordFieldSet set, Guid recordId, IReadOnlyCollection<string>? keys, ILogger logger, CancellationToken cancellationToken)
    {
        if (!EntityAccessFilter.TryResolveEntitySet(set.Table, out var entitySet))
        {
            return CardRead.Failed(CardReadOutcome.NotFound);
        }

        var fields = set.Fields.Where(f => keys is null || keys.Contains(f.Key)).ToList();
        var select = string.Join(',', fields.Select(ColumnOf).Append("versionnumber"));

        DataverseUserResponse response;
        try
        {
            response = await user.GetWithFormattedValuesAsync($"{entitySet}({recordId:D})?$select={select}", cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogError("Record card read failed ({ExceptionType}).", ex.GetType().Name);
            return CardRead.Failed(CardReadOutcome.Fault);
        }

        if (!response.IsSuccess)
        {
            return CardRead.Failed(response.ErrorCode == DataverseUserClientErrorCodes.UserContextRequired
                ? CardReadOutcome.UserContextRequired
                : response.StatusCode is StatusCodes.Status403Forbidden or StatusCodes.Status404NotFound
                    ? CardReadOutcome.NotFound
                    : CardReadOutcome.Fault);
        }

        if (response.Body is not { ValueKind: JsonValueKind.Object } body)
        {
            return CardRead.Failed(CardReadOutcome.Fault);
        }

        // Which present-but-null fields are blank and which may be hidden: asked once, only when there is a null.
        var nulls = fields.Where(f => body.TryGetProperty(ColumnOf(f), out var v) && v.ValueKind == JsonValueKind.Null).ToList();
        var blank = nulls.Count == 0
            ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            : await ReadExplicitlyUnsecuredAsync(user, set, logger, cancellationToken);

        var card = new List<CardField>(fields.Count);
        foreach (var field in fields)
        {
            if (!body.TryGetProperty(ColumnOf(field), out var raw))
            {
                continue; // not returned: unreadable, so omitted
            }

            if (raw.ValueKind == JsonValueKind.Null)
            {
                if (blank.Contains(field.LogicalName))
                {
                    card.Add(new CardField(field.Key, field.Label, field.Editable, null, null, false));
                }

                continue; // hidden or blank cannot be told apart, and no catalog proof it is blank: omitted
            }

            card.Add(CardFieldOf(field, raw, body));
        }

        return new CardRead(CardReadOutcome.Read, card, RowVersionOf(body));
    }

    /// <summary>The Web API property of a field: a lookup is <c>_{name}_value</c>.</summary>
    private static string ColumnOf(RecordField field) => field.Lookup is null ? field.LogicalName : $"_{field.LogicalName}_value";

    private static CardField CardFieldOf(RecordField field, JsonElement raw, JsonElement body)
    {
        if (field.Lookup is not null)
        {
            var display = body.TryGetProperty(ColumnOf(field) + "@OData.Community.Display.V1.FormattedValue", out var formatted)
                          && formatted.ValueKind == JsonValueKind.String
                ? WorklistItemSummary.Clip(formatted.GetString(), ValueBytes)
                : null;
            var id = raw.ValueKind == JsonValueKind.String ? TryReadId(raw.GetString()!)?.ToString("D") : null;
            return new CardField(field.Key, field.Label, field.Editable, display, id, false);
        }

        var text = raw.ValueKind switch
        {
            JsonValueKind.String => raw.GetString(),
            JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => raw.ToString(),
            _ => null,
        };
        var budget = field.Key == "description" ? DescriptionBytes : ValueBytes;
        var clipped = WorklistItemSummary.Clip(text, budget);
        return new CardField(field.Key, field.Label, field.Editable, clipped, null, !string.Equals(clipped, text, StringComparison.Ordinal));
    }

    /// <summary>The row version as text: the number of <c>@odata.etag</c> (<c>W/"123"</c>), else <c>versionnumber</c>; null when neither is there.</summary>
    internal static string? RowVersionOf(JsonElement body)
    {
        if (body.TryGetProperty("@odata.etag", out var etag) && etag.ValueKind == JsonValueKind.String
            && EtagVersion.Match(etag.GetString()!) is { Success: true } match)
        {
            return match.Groups["v"].Value;
        }

        return body.TryGetProperty("versionnumber", out var version) && version.ValueKind == JsonValueKind.Number
            && version.TryGetInt64(out var number)
                ? number.ToString(CultureInfo.InvariantCulture)
                : null;
    }

    /// <summary>
    /// The logical names of the table's columns whose metadata, read AS THE CALLER, says <c>IsSecured == false</c> (the one predicate:
    /// <see cref="FieldSecuredSourceRule.CountsAsSecured"/>). A failed or malformed catalog read is an empty set, so every null field stays omitted.
    /// </summary>
    private static async Task<HashSet<string>> ReadExplicitlyUnsecuredAsync(
        IDataverseUserClient user, RecordFieldSet set, ILogger logger, CancellationToken cancellationToken)
    {
        var unsecured = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var path = $"{FieldMappingPushLookups.AttributeMetadataPath(set.Table)}?$select=LogicalName,{FieldSecuredSourceRule.IsSecuredProperty}";
            var response = await user.GetAsync(path, cancellationToken);
            if (response is { IsSuccess: true, Body: { ValueKind: JsonValueKind.Object } body }
                && body.TryGetProperty("value", out var rows) && rows.ValueKind == JsonValueKind.Array)
            {
                foreach (var row in rows.EnumerateArray())
                {
                    if (row.ValueKind == JsonValueKind.Object
                        && row.TryGetProperty("LogicalName", out var name) && name.ValueKind == JsonValueKind.String
                        && !FieldSecuredSourceRule.CountsAsSecured(row.TryGetProperty(FieldSecuredSourceRule.IsSecuredProperty, out var flag) ? flag : null))
                    {
                        unsecured.Add(name.GetString()!);
                    }
                }
            }
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Record card field-security catalog read failed ({ExceptionType}); null fields stay omitted.", ex.GetType().Name);
        }

        return unsecured;
    }

    // ---- results ---------------------------------------------------------------------------------------------------------------------

    /// <summary>The error result of a failed read: not-found (one answer), user context, or the fixed unavailable text.</summary>
    internal static CallToolResult ReadFailure(CardReadOutcome outcome, HttpContext? http) =>
        DocumentToolSupport.Failure(
            outcome switch
            {
                CardReadOutcome.NotFound => NotFound,
                CardReadOutcome.UserContextRequired => DocumentToolSupport.UserContextRequired,
                _ => Unavailable,
            },
            http);

    /// <summary>The size of <paramref name="result"/> as the MCP wire writes it, in UTF-8 bytes.</summary>
    internal static int WireBytes(CallToolResult result) =>
        System.Text.Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(result, ModelContextProtocol.McpJsonUtilities.DefaultOptions));

    /// <summary>The open link of the record, or null when the environment URL is not a usable https base.</summary>
    internal static string? OpenLink(string? environmentUrl, RecordFieldSet set, Guid recordId) =>
        SearchToolSupport.OpenLink(DecisionsTextSummary.ConsoleBaseUrl(environmentUrl), set.Table, recordId.ToString("D"));

    /// <summary>The result of a tool whose resolution did not resolve: the not-found / ambiguous / refused error, or the fault.</summary>
    internal static CallToolResult ResolutionFailure(RecordResolution resolution, string toolName, HttpContext? http, ILogger logger)
    {
        if (resolution.Fault is { } fault)
        {
            logger.LogError(
                "MCP tool {ToolName}: the record lookup failed ({ExceptionType}). CorrelationId={CorrelationId}",
                toolName, fault.GetType().Name, http?.TraceIdentifier);
            return DocumentToolSupport.Failure(Unavailable, http);
        }

        return DocumentToolSupport.Failure(resolution.Error ?? NotFound, http);
    }
}
