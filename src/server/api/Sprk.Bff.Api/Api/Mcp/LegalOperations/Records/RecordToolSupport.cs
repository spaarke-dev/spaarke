using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http.HttpResults;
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
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Documents;
using Sprk.Bff.Api.Services.Records;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Services.Workspace;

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

    /// <summary>
    /// The most time the Dataverse lookup by number or title takes, its Read checks included: a slow or throttled Dataverse answers "could
    /// not check" well inside the host's 30 s, with room left for the search before it and the card read after it.
    /// </summary>
    internal static readonly TimeSpan LookupBudget = TimeSpan.FromSeconds(10);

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
    /// The search index lags behind Dataverse, so a record created a moment ago is not in it yet: when the search has no exact match, or
    /// one by title (a newer record may share the title), the number or title is looked up in Dataverse as the caller
    /// (<see cref="ResolveInDataverseAsync"/>, GitHub #4622). A number is unique, so one match by number is the record.
    /// A record the caller cannot read, in any path, is the same <see cref="NotFound"/> as one that does not exist.
    /// <paramref name="retryTool"/> is the tool the ambiguous answer tells the model to call again (task 042: the update tool names itself).
    /// </summary>
    internal static async Task<RecordResolution> ResolveAsync(
        HttpContext http, CallerRecordAccessProbe probe, IDataverseUserClient user, RecordFieldSet set, string record, ILogger logger,
        CancellationToken cancellationToken, string retryTool = ShowRecordTool.ToolName, TimeSpan? lookupBudget = null)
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

        var budget = lookupBudget ?? LookupBudget;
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
            return await ResolveInDataverseAsync(http, probe, user, set, record, null, logger, budget, cancellationToken, retryTool);
        }

        if (exact.Count > 1)
        {
            return new RecordResolution(Guid.Empty, AmbiguousError(set, [.. exact.Take(MaxCandidates).Select(CandidateOf)], retryTool), null);
        }

        var match = TryReadId(exact[0].RecordId)!.Value;
        return exact[0].ReferenceNumbers?.Any(n => RecordFieldSets.Normalize(n) == wanted) == true
            ? new RecordResolution(match, null, null)
            : await ResolveInDataverseAsync(http, probe, user, set, record, (match, CandidateOf(exact[0])), logger, budget, cancellationToken, retryTool);
    }

    /// <summary>
    /// The exact number or title looked up in Dataverse AS THE CALLER (<see cref="IDataverseUserClient"/>; nothing falls back to app-only),
    /// matched by the same rule as the search. Each match is then decided by the caller's Read right on the record, the decision an id gets
    /// (<see cref="ResolveIdAsync"/>), before its number or title can appear in an answer. Several readable matches are ambiguous, counting
    /// <paramref name="known"/> (the one match the search has, already checked as the caller). A read that could not answer is
    /// <see cref="Unavailable"/>, never "not found". At most <see cref="MaxCandidates"/> records are checked, within <paramref name="budget"/>
    /// for the whole lookup; a match left unchecked counts as a check that did not answer. Logs carry no number and no title.
    /// </summary>
    private static async Task<RecordResolution> ResolveInDataverseAsync(
        HttpContext http, CallerRecordAccessProbe probe, IDataverseUserClient user, RecordFieldSet set, string record,
        (Guid Id, RecordCandidate Candidate)? known, ILogger logger, TimeSpan budget, CancellationToken cancellationToken, string retryTool)
    {
        if (!EntityAccessFilter.TryResolveEntitySet(set.Table, out var entitySet))
        {
            return new RecordResolution(Guid.Empty, NotFound, null);
        }

        var idColumn = set.Table + "id";
        var numberColumn = set.Fields.Single(f => f.Key == "number").LogicalName;
        var titleColumn = set.Fields.Single(f => f.Key == "title").LogicalName;

        // As typed, and with its runs of whitespace collapsed (a stored title may have either). The eq form of the literal: a contains()
        // literal also escapes % _ [, which eq would compare as text.
        var filter = string.Join(" or ", new[] { record.Trim(), string.Join(' ', record.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)) }
            .Distinct(StringComparer.Ordinal)
            .Select(DataverseContactIdentityStore.Literal)
            .Select(literal => $"{numberColumn} eq '{literal}' or {titleColumn} eq '{literal}'"));

        using var budgeted = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budgeted.CancelAfter(budget);

        DataverseUserResponse response;
        try
        {
            response = await user.GetAsync(
                $"{entitySet}?$select={idColumn},{numberColumn},{titleColumn}"
                + $"&$filter={filter}&$orderby=createdon desc&$top={SearchPageSize}",
                budgeted.Token);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogError("Record lookup by number or title failed ({ExceptionType}).", ex.GetType().Name);
            return new RecordResolution(Guid.Empty, Unavailable, null);
        }

        if (!response.IsSuccess)
        {
            return new RecordResolution(
                Guid.Empty,
                response.ErrorCode == DataverseUserClientErrorCodes.UserContextRequired
                    ? DocumentToolSupport.UserContextRequired
                    : response.StatusCode is StatusCodes.Status403Forbidden ? NotFound : Unavailable,
                null);
        }

        if (response.Body is not { ValueKind: JsonValueKind.Object } body
            || !body.TryGetProperty("value", out var rows) || rows.ValueKind != JsonValueKind.Array)
        {
            return new RecordResolution(Guid.Empty, Unavailable, null);
        }

        static string? TextOf(JsonElement row, string column) =>
            row.TryGetProperty(column, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

        var wanted = RecordFieldSets.Normalize(record);
        List<(Guid Id, RecordCandidate Candidate)> readable = known is { } first ? [first] : [];
        // A match that was not checked, or rows past a full page, may be the record or a second one.
        var incomplete = rows.GetArrayLength() >= SearchPageSize;
        var attempts = 0;
        foreach (var row in rows.EnumerateArray())
        {
            var (number, title) = (TextOf(row, numberColumn), TextOf(row, titleColumn));
            if (TextOf(row, idColumn) is not { } text || TryReadId(text) is not { } id
                || (RecordFieldSets.Normalize(number) != wanted && RecordFieldSets.Normalize(title) != wanted)
                || readable.Any(r => r.Id == id))
            {
                continue;
            }

            if (attempts == MaxCandidates || budgeted.IsCancellationRequested)
            {
                incomplete = true;
                break;
            }

            attempts++;
            try
            {
                if (!(await ResolveIdAsync(http, probe, set, id, logger, budgeted.Token)).Resolved)
                {
                    incomplete = true;
                    continue;
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // The budget ran out, not the client's request.
                incomplete = true;
                break;
            }

            readable.Add((id, new RecordCandidate(
                SearchToolSupport.CleanText(number, SearchToolSupport.ReferenceNumberChars),
                SearchToolSupport.CleanText(title, CandidateTitleChars) ?? string.Empty)));
            if (readable.Count == MaxCandidates)
            {
                break;
            }
        }

        return readable.Count switch
        {
            // Dataverse returned a match to the caller, so they can read it, yet its Read decision refused (it answers a fault as a refusal):
            // neither "not found" nor "the only one" is known. The same holds for a match that was not checked. It is the
            // answer the search gives for a withheld match. A record the caller cannot read is not in the rows at all, so it stays "not found".
            0 or 1 when incomplete => new RecordResolution(Guid.Empty, FindRecordsTool.AccessCheckUnavailable, null),
            0 => new RecordResolution(Guid.Empty, NotFound, null),
            1 => new RecordResolution(readable[0].Id, null, null),
            _ => new RecordResolution(Guid.Empty, AmbiguousError(set, [.. readable.Select(r => r.Candidate)], retryTool), null),
        };
    }

    /// <summary>The record of an id: the caller's Read right on it decides (see <see cref="ResolveAsync"/>).</summary>
    internal static async Task<RecordResolution> ResolveIdAsync(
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
    private static McpToolError AmbiguousError(RecordFieldSet set, IReadOnlyList<RecordCandidate> candidates, string retryTool)
    {
        var lines = candidates.Select(c => $"- {(c.Number is null ? string.Empty : McpText.SingleLine(c.Number) + ": ")}{McpText.SingleLine(c.Title)}");
        var message =
            $"More than one {set.RecordType} matches. Ask the user which one, then call {retryTool} again with its number:\n"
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

    // ---- staged files (task 024, FR-02) ----------------------------------------------------------------------------------------------

    /// <summary><c>reasonCode</c> of more than <see cref="RecordDraftStore.MaxFiles"/> files (the store's own code).</summary>
    internal const string FilesTooManyReasonCode = RecordDraftStore.TooManyFilesReasonCode;

    /// <summary><c>reasonCode</c> of a file over 10 MB or a set over 30 MB, decoded (the store's own code).</summary>
    internal const string FilesTooLargeReasonCode = RecordDraftStore.FilesTooLargeReasonCode;

    /// <summary><c>reasonCode</c> of a file whose extension or declared content type is not on the pre-fill allow-list.</summary>
    internal const string FileTypeNotAllowedReasonCode = "record.file_type_not_allowed";

    /// <summary><c>reasonCode</c> of a file whose content is not base64 (or decodes to nothing).</summary>
    internal const string FileInvalidReasonCode = "record.file_invalid";

    /// <summary>The longest file name accepted, in characters.</summary>
    internal const int MaxFileNameChars = 255;

    /// <summary>One file as the call sent it: its name, declared content type (empty when none) and base64 content. Never logged.</summary>
    internal sealed record StagedFileArgument(string Name, string ContentType, string Content);

    /// <summary>
    /// Checks and decodes the files of a create call against FR-02, in the FR-02 order (closed): more than 5 files is
    /// <see cref="FilesTooManyReasonCode"/>; a file over 10 MB or a set over 30 MB decoded is <see cref="FilesTooLargeReasonCode"/>
    /// (measured from the base64 length before anything is decoded, and again after); an extension or content type outside
    /// <c>.pdf .docx .xlsx .eml</c> is <see cref="FileTypeNotAllowedReasonCode"/>; content that is not base64, or decodes to nothing, is
    /// <see cref="FileInvalidReasonCode"/>, and so is a name the save would refuse (<see cref="StagedDocumentPersistService.IsSafeFileName"/>)
    /// or that repeats an earlier file's: the save runs after the record exists, too late to send the file again. The per-file rule is the Console's (<see cref="PreFillStagedFile.ValidateStagedFiles"/>,
    /// one rule). Returns the error, or <c>null</c> with the decoded files. Messages name files by position, never by name (ADR-015).
    /// </summary>
    internal static McpToolError? CheckFiles(IReadOnlyList<StagedFileArgument> files, out IReadOnlyList<RecordDraftFileInput> decoded)
    {
        decoded = [];
        if (files.Count > RecordDraftStore.MaxFiles)
        {
            return new McpToolError(
                FilesTooManyReasonCode,
                $"At most {RecordDraftStore.MaxFiles} files can be attached to one draft; {files.Count} were sent. Send fewer files.",
                StatusCodes.Status400BadRequest);
        }

        // Size first, from the base64 length (exact for well-formed base64): a set over the limits is refused before it is decoded.
        if (OverSizeLimits(files.Select(f => Base64DecodedLength(f.Content)).ToList()))
        {
            return TooLarge();
        }

        var bytes = files.Select(f => TryDecodeBase64(f.Content)).ToList();
        if (OverSizeLimits(bytes.Select(b => (long)(b?.Length ?? 0)).ToList()))
        {
            return TooLarge();
        }

        // The Console's per-file rule (extension, declared content type, size). A file that did not decode is checked on its name and type
        // only (a one-byte placeholder), so the type refusal comes before the content refusal, as FR-02 orders them.
        var problems = PreFillStagedFile.ValidateStagedFiles(
            [.. files.Select((f, i) => new PreFillStagedFile(f.Name, f.ContentType, bytes[i] is { Length: > 0 } b ? b : PlaceholderContent))]);
        if (problems.FirstOrDefault(p => p.Refusal is PreFillFileRefusal.TypeNotAllowed or PreFillFileRefusal.ContentTypeNotAllowed) is { } type)
        {
            // Same code for both (FR-02), but different words: a model that sent a right extension with a wrong or generic content type
            // (application/octet-stream is common) must be told to fix the contentType, not to leave the file out.
            return new McpToolError(
                FileTypeNotAllowedReasonCode,
                type.Refusal == PreFillFileRefusal.ContentTypeNotAllowed
                    ? $"File {type.Index + 1} has a contentType that is not accepted. The accepted content types are application/pdf, "
                      + "application/vnd.openxmlformats-officedocument.wordprocessingml.document, "
                      + "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet and message/rfc822. "
                      + "Send the call again with the right contentType for that file, or leave contentType out."
                    : $"File {type.Index + 1} is not a type that can be attached. Only PDF, DOCX, XLSX and EML files (.pdf, .docx, .xlsx, .eml) can be attached; leave the others out.",
                StatusCodes.Status400BadRequest);
        }

        if (problems.Any(p => p.Refusal == PreFillFileRefusal.TooLarge))
        {
            return TooLarge();
        }

        var unreadable = bytes.FindIndex(b => b is not { Length: > 0 });
        if (unreadable >= 0)
        {
            return new McpToolError(
                FileInvalidReasonCode,
                $"File {unreadable + 1} could not be read: its content must be the file's bytes, not empty, encoded as base64.",
                StatusCodes.Status400BadRequest);
        }

        var unsafeName = files.ToList().FindIndex(f => !StagedDocumentPersistService.IsSafeFileName(f.Name));
        if (unsafeName >= 0)
        {
            return new McpToolError(
                FileInvalidReasonCode,
                $"File {unsafeName + 1} has a name that cannot be used. A file name cannot contain two dots in a row, a line break or any of "
                + "< > : \" / \\ | ? *. Send the call again with a corrected name for that file.",
                StatusCodes.Status400BadRequest);
        }

        var repeated = StagedDocumentPersistService.FirstRepeatedName([.. files.Select(f => f.Name)]);
        if (repeated >= 0)
        {
            return new McpToolError(
                FileInvalidReasonCode,
                $"File {repeated + 1} has the same name as an earlier file. Each file needs its own name: send the call again with a different name for it, "
                + "or leave it out if it is the same file.",
                StatusCodes.Status400BadRequest);
        }

        decoded = [.. files.Select((f, i) => new RecordDraftFileInput(f.Name, f.ContentType, bytes[i]!))];
        return null;

        static McpToolError TooLarge() => new(
            FilesTooLargeReasonCode,
            "The files are too large: each file can be at most 10 MB and all files together at most 30 MB. Send fewer or smaller files.",
            StatusCodes.Status400BadRequest);
    }

    private static readonly ReadOnlyMemory<byte> PlaceholderContent = new byte[] { 0 };

    private static bool OverSizeLimits(IReadOnlyList<long> sizes) =>
        sizes.Any(s => s > RecordDraftStore.MaxFileBytes) || sizes.Sum() > RecordDraftStore.MaxTotalBytes;

    /// <summary>
    /// The decoded length of well-formed base64 text: three bytes per four characters, less the padding. Whitespace (the line breaks of
    /// 76-character wrapped base64) does not count: <see cref="Convert.TryFromBase64String"/> skips it, so counting it would refuse a
    /// file just under 10 MB. A malformed text only has to come out at most as large as it really is: the exact check follows the decode.
    /// </summary>
    internal static long Base64DecodedLength(string content)
    {
        var whitespace = 0L;
        foreach (var c in content)
        {
            if (c is ' ' or '\t' or '\r' or '\n')
            {
                whitespace++;
            }
        }

        var trimmed = content.AsSpan().TrimEnd(" \t\r\n");
        var padding = trimmed.EndsWith("==", StringComparison.Ordinal) ? 2 : trimmed.EndsWith("=", StringComparison.Ordinal) ? 1 : 0;
        return Math.Max(0, ((content.Length - whitespace) / 4 * 3) - padding);
    }

    /// <summary>The bytes of <paramref name="content"/>, or <c>null</c> when it is not base64.</summary>
    private static byte[]? TryDecodeBase64(string content)
    {
        var buffer = new byte[(content.Length + 3) / 4 * 3];
        if (!Convert.TryFromBase64String(content, buffer, out var written))
        {
            return null;
        }

        return written == buffer.Length ? buffer : buffer.AsSpan(0, written).ToArray();
    }

    // ---- the create decision's refusal (task 024, FR-01 b) ---------------------------------------------------------------------------

    /// <summary>
    /// The child-records route's answer to a create refusal, as a tool error: the <c>reasonCode</c> and status
    /// <see cref="ChildRecordEndpoints.RefusalResult"/> gives the same refusal (its <c>reasonCode</c>, or the shared map's <c>errorCode</c>),
    /// with fixed words (the route's detail can carry Dataverse text; ADR-015). No caller on the Dataverse side is
    /// <see cref="DocumentToolSupport.UserContextRequired"/>. Anything the route would not render as a problem fails closed to its
    /// no-decision code. <paramref name="atCommit"/> (task 026): the words of the commit, where nothing was created and the draft is kept;
    /// the code and status are the same.
    /// </summary>
    internal static McpToolError CreateRefusalError(RecordCreationRefusal refusal, RecordFieldSet set, string? traceId, bool atCommit = false)
    {
        var (status, code) = ChildRecordEndpoints.RefusalResult(refusal, set.Table, traceId ?? string.Empty) is ProblemHttpResult { ProblemDetails: { } problem }
            ? (problem.Status ?? StatusCodes.Status500InternalServerError, ReasonCodeOf(problem))
            : (StatusCodes.Status500InternalServerError, ChildRecordEndpoints.NoDecisionCode);

        if (code == DataverseUserClientErrorCodes.UserContextRequired)
        {
            return DocumentToolSupport.UserContextRequired;
        }

        var noun = set.RecordType;
        if (atCommit)
        {
            return new McpToolError(code, CommitRefusalText(status, refusal.Kind, noun), status);
        }

        var message = status switch
        {
            StatusCodes.Status401Unauthorized or StatusCodes.Status403Forbidden =>
                $"The signed-in user may not create a {noun} in Spaarke, so no draft was staged.",
            StatusCodes.Status409Conflict =>
                $"A {noun} cannot be created for the signed-in user right now (Spaarke could not decide who would own it), so no draft was staged. Ask a Spaarke administrator.",
            >= StatusCodes.Status500InternalServerError or StatusCodes.Status429TooManyRequests =>
                $"Whether the signed-in user may create a {noun} could not be checked just now, so no draft was staged. Try again shortly.",
            _ => $"A {noun} could not be staged for the signed-in user, so no draft was staged.",
        };
        return new McpToolError(code, message, status);
    }

    /// <summary>The commit's words for a refusal: nothing was created and the draft is kept, so the user can correct the form and press Finish again.</summary>
    private static string CommitRefusalText(int status, RecordCreationRefusalKind kind, string noun) => status switch
    {
        StatusCodes.Status401Unauthorized or StatusCodes.Status403Forbidden =>
            $"The signed-in user may not create this {noun} in Spaarke (a right, or a record it links to, they may not use), so nothing was created. The draft is kept.",
        StatusCodes.Status409Conflict when kind != RecordCreationRefusalKind.OwnerUnresolved =>
            $"The {noun} could not be created just now because of a conflict in Spaarke (for example its number), so nothing was created. The draft is kept; try again shortly, or ask a Spaarke administrator.",
        StatusCodes.Status409Conflict =>
            $"The {noun} cannot be created for the signed-in user right now (Spaarke could not decide who would own it), so nothing was created. The draft is kept. Ask a Spaarke administrator.",
        >= StatusCodes.Status500InternalServerError or StatusCodes.Status429TooManyRequests =>
            $"The {noun} could not be created just now, so nothing was created. The draft is kept; try again shortly.",
        _ => $"The {noun} could not be created with these values, so nothing was created. The draft is kept; correct the form and press Finish again.",
    };

    private static string ReasonCodeOf(Microsoft.AspNetCore.Mvc.ProblemDetails problem) =>
        (problem.Extensions.TryGetValue("reasonCode", out var reason) && reason is string r ? r : null)
        ?? (problem.Extensions.TryGetValue("errorCode", out var error) && error is string e ? e : null)
        ?? ChildRecordEndpoints.NoDecisionCode;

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
