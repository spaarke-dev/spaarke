using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Ai.Handlers.Dataverse;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;

namespace Sprk.Bff.Api.Services.Ai.Handlers;

/// <summary>
/// Chat-side typed handler for the <c>dataverse.search_data</c> tool — keyword search over
/// Dataverse records via the Dataverse Search API under the user's OBO token
/// (spaarke-ai-architecture-redesign-r1 task 008, FR-P0-07 read half).
/// </summary>
/// <remarks>
/// <para>
/// <b>ADR-039 contract freeze</b>: name + argument shape mirror the GA Dataverse MCP
/// <c>search_data</c> tool — <c>search_data(query, scope)</c> returning filesystem-style
/// record paths (<c>tables/{table}/records/{guid}</c>). See <see cref="DataverseToolNames"/>
/// for the frozen-name citation.
/// </para>
/// <para>
/// <b>Documented deviation (native transport)</b>: GA MCP requires <c>scope</c> (an MCP scope
/// name discovered via <c>describe('scopes/')</c>). The native transport has no MCP scope
/// registry, so <c>scope</c> is OPTIONAL here and doubles as a comma-separated list of table
/// logical names to restrict the search (e.g. <c>"account,contact"</c>); when omitted, all
/// search-enabled tables are searched. The property NAME and position are frozen, so a future
/// MCP transport swap only tightens the schema (a Dataverse data edit, not a code change).
/// </para>
/// <para>
/// <b>User-OBO ONLY (spec MUST rule)</b>: the search executes through
/// <see cref="IDataverseUserClient"/> — Dataverse Search applies the calling user's security
/// roles + row-level security to results. No app-only client is reachable (task-012 audit), except the one below.
/// </para>
/// <para>
/// <b>The "User-OBO ONLY" rule is AMENDED for ONE dependency — unified-access-control-r2 task 188, main-session decision
/// 2026-10-20 (CLAUDE.md §6.5 path B; APPROVED, owner round 111, 2026-10-21)</b>: an EXTERNAL caller's <c>sprk_document</c> rows
/// are decided by THE external document narrowing through <see cref="AppOnlyDocumentNarrowing"/>, which re-reads those
/// documents BY ID under the BFF's app-only identity (the external plane's reader) and returns ONLY a hide decision: a
/// link field security masks for the user can never read as "no link". It can only HIDE a row the user's own read returned;
/// no app-only data reaches the result, and nothing else of the app-only reader is reachable (a delegate). Every query whose
/// rows reach the model still runs as the user.
/// Task 188 round 3 slice C: an external caller's <c>sprk_analysis</c> and <c>sprk_analysisoutput</c> rows are hidden when
/// their source document or an analysis's output file is (or cannot be decided), through the same seam's hide-only overload
/// (<see cref="AppOnlyDocumentNarrowingExtensions.HiddenDocumentIdsAsync"/>); their source links are read as the user
/// (<see cref="ExternalCallerCommunicationGuard.ReadSourceDocumentIdsAsync"/>).
/// ebilling-r1 task 098 (procedure-and-file-model 9.1, (a')): a SECOND hide-only app-only seam,
/// <see cref="AppOnlyInvoiceFamilyHiding"/>, drops an external caller's invoice-family hit (an invoice, or a row derived from
/// one: line, approval, submission, correction, external identifier, Stored File, Signal, Decision Record) whose invoice the
/// (a') predicate hides. Same shape as the narrowing seam: it reads by id app-only and returns only a hide decision, so it can
/// only HIDE a row the user's own search returned. (Raised with uac-r2 as an amendment to the round-111 exception.)
/// uac-r2 task 191h (#2189): a THIRD hide-only app-only seam, <see cref="AppOnlyExternalVisibility"/> (THE external visibility
/// predicate), drops an external caller's hit on any root or lineage-child table the predicate does not show. Same shape: by
/// id, a hide decision only.
/// </para>
/// <para>
/// <b>ADR-015 / NFR-07</b>: telemetry carries query LENGTH + entity filter + result count +
/// duration — never the query text (user-authored) and never result content.
/// </para>
/// <para>
/// <b>ISS-010 quick fix (external-access r3 task 078)</b>: for an EXTERNAL caller (systemuser flagged
/// <c>sprk_isexternal</c>, or unresolvable — fail closed) no hit from a communication-family table reaches the result:
/// family names are removed from the entity filter (a filter of only family names makes no search call) and family hits
/// are dropped by <c>entityname</c> after every call, the unscoped retry included; a <c>sprk_document</c> hit whose
/// related communication fails the rule is dropped too. Counts are post-filter and no warning reveals a drop. See
/// <see cref="ExternalCallerCommunicationGuard"/>. Internal callers are unchanged.
/// </para>
/// </remarks>
public sealed partial class DataverseSearchDataHandler : IToolHandler
{
    private const string HandlerIdValue = nameof(DataverseSearchDataHandler);

    /// <summary>Result cap sent to the Dataverse Search API (ADR-016 quota posture).</summary>
    internal const int SearchTop = 25;

    [GeneratedRegex(@"^[a-z][a-z0-9_]*\z")]
    private static partial Regex LogicalNameRegex();

    private readonly IDataverseUserClient _dataverse;
    private readonly ILogger<DataverseSearchDataHandler> _logger;
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly ICallerSystemUserResolver _callerResolver;
    private readonly ISystemUserIdentityResolver _identityResolver;
    /// <summary>Task 188: THE document narrowing, app-only by id (see the remarks: the one amended dependency).</summary>
    private readonly AppOnlyDocumentNarrowing _narrowDocuments;
    /// <summary>Task 098: the (a') invoice-family hiding, app-only by id, hide-only (see the remarks).</summary>
    private readonly AppOnlyInvoiceFamilyHiding _hideInvoiceFamily;
    /// <summary>Task 191h: THE external visibility predicate, app-only by id, hide-only (see the remarks).</summary>
    private readonly AppOnlyExternalVisibility _externalVisibility;

    public DataverseSearchDataHandler(
        IDataverseUserClient dataverse,
        ILogger<DataverseSearchDataHandler> logger,
        IHttpContextAccessor httpContextAccessor,
        ICallerSystemUserResolver callerResolver,
        ISystemUserIdentityResolver identityResolver,
        AppOnlyDocumentNarrowing narrowDocuments,
        AppOnlyInvoiceFamilyHiding hideInvoiceFamily,
        AppOnlyExternalVisibility externalVisibility)
    {
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _httpContextAccessor = httpContextAccessor ?? throw new ArgumentNullException(nameof(httpContextAccessor));
        _callerResolver = callerResolver ?? throw new ArgumentNullException(nameof(callerResolver));
        _identityResolver = identityResolver ?? throw new ArgumentNullException(nameof(identityResolver));
        _narrowDocuments = narrowDocuments ?? throw new ArgumentNullException(nameof(narrowDocuments));
        _hideInvoiceFamily = hideInvoiceFamily ?? throw new ArgumentNullException(nameof(hideInvoiceFamily));
        _externalVisibility = externalVisibility ?? throw new ArgumentNullException(nameof(externalVisibility));
    }

    /// <inheritdoc />
    public string HandlerId => HandlerIdValue;

    /// <inheritdoc />
    public ToolHandlerMetadata Metadata { get; } = new(
        Name: "Dataverse Search Data",
        // FR-A-01 (AIR2-020): mirror of the authored sprk_description in infra/dataverse/sprk_analysistool-dataverse-search-data-row.json — keep byte-equal; edit the JSON, not this literal.
        Description: @"Searches Dataverse records for keywords under the calling user's permissions and returns matching records as citable paths (tables/{table}/records/{guid}) with relevance scores. Use this when the user asks to find records by name, keyword, or phrase and the exact table or column is unknown. For structured filtering on known columns use dataverse.read_query instead. Use dataverse.describe on a returned path to read the full record. Results respect the current user's Dataverse security roles and row-level security. Spaarke entity map (use these logical names): 'matter'/'case'/'deal' = sprk_matter (key columns sprk_mattername, sprk_matternumber, sprk_matterdescription, statuscode; lookups sprk_practicearea, sprk_mattertype, sprk_assignedattorney1 to contact, sprk_externalaccount to account). 'project'/'workstream' = sprk_project (sprk_projectname, sprk_projectnumber). 'document'/'contract'/'file' = sprk_document (sprk_documentname, sprk_filename, sprk_documenttype, sprk_filesummary; lookups sprk_matter, sprk_project). People = contact; client companies = account; law firms/vendors = sprk_organization.",
        Version: "1.0.0",
        SupportedInputTypes: new[] { "text/plain" },
        Parameters: new[]
        {
            new ToolParameterDefinition(
                "query",
                "Search keywords or phrase.",
                ToolParameterType.String,
                Required: true),
            new ToolParameterDefinition(
                "scope",
                "Optional search scope (GA MCP contract compatibility). On the native transport: a comma-separated " +
                "list of table logical names to restrict the search (e.g. 'sprk_matter,account'; common short names " +
                "like 'matter'/'project'/'invoice' are accepted and normalized). Omit to search all " +
                "search-enabled tables.",
                ToolParameterType.String,
                Required: false)
        });

    /// <inheritdoc />
    public IReadOnlyList<ToolType> SupportedToolTypes { get; } = new[] { ToolType.Custom };

    /// <inheritdoc />
    public InvocationContextKind SupportedInvocationContexts => InvocationContextKind.Chat;

    /// <inheritdoc />
    public ToolValidationResult Validate(ToolExecutionContext context, AnalysisTool tool) =>
        ToolValidationResult.Failure(
            "DataverseSearchDataHandler is chat-context-only (agent-loop tool). Playbook-context invocation is unsupported.");

    /// <inheritdoc />
    public Task<ToolResult> ExecuteAsync(ToolExecutionContext context, AnalysisTool tool, CancellationToken cancellationToken) =>
        Task.FromResult(ToolResult.Error(
            HandlerId, tool.Id, tool.Name,
            "DataverseSearchDataHandler is chat-context-only (agent-loop tool). Playbook-context invocation is unsupported.",
            ToolErrorCodes.ValidationFailed));

    /// <inheritdoc />
    public ToolValidationResult ValidateChat(ChatInvocationContext context, AnalysisTool tool)
    {
        if (string.IsNullOrWhiteSpace(context.TenantId))
            return ToolValidationResult.Failure("TenantId is required.");

        if (!TryParseArgs(context.ToolArgumentsJson, out _, out _, out var error))
            return ToolValidationResult.Failure(error!);

        return ToolValidationResult.Success();
    }

    /// <inheritdoc />
    public async Task<ToolResult> ExecuteChatAsync(
        ChatInvocationContext context,
        AnalysisTool tool,
        CancellationToken cancellationToken)
    {
        var startedAt = DateTimeOffset.UtcNow;
        var stopwatch = Stopwatch.StartNew();

        if (!TryParseArgs(context.ToolArgumentsJson, out var query, out var scope, out var parseError))
        {
            return Error(tool, parseError!, ToolErrorCodes.ValidationFailed, startedAt);
        }

        // Parse scope into a table logical-name filter (native-transport interpretation).
        // G-P3 UAT round-1 H8 (2026-07-07): the model frequently passes CANONICAL entity
        // names ("matter", "projects") instead of Dataverse logical names — those pass the
        // shape regex, reach the Search API as entities:["matter"], and the API rejects the
        // WHOLE query, which surfaced to the operator as "a technical issue with the
        // search". Canonical/plural forms now normalize to their logical names.
        var entityFilter = new List<string>();
        var warnings = new List<string>();
        if (!string.IsNullOrWhiteSpace(scope))
        {
            foreach (var candidate in scope.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var normalized = ToTableLogicalName(candidate.ToLowerInvariant());
                if (LogicalNameRegex().IsMatch(normalized))
                {
                    entityFilter.Add(normalized);
                }
                else
                {
                    warnings.Add($"Scope entry '{candidate}' is not a table logical name and was ignored (native transport does not implement MCP scopes).");
                }
            }
        }

        // A scope that named only tables the tools do not read makes no search at all, never an unscoped one.
        if (entityFilter.RemoveAll(ToolExcludedTables.Contains) > 0)
        {
            warnings.Add(ToolExcludedTables.RefusalMessage);
            if (entityFilter.Count == 0)
            {
                stopwatch.Stop();
                return Completed(context, tool, query.Length, "(none)", new List<object>(), new List<ToolResultCitation>(),
                    warnings, startedAt, stopwatch.ElapsedMilliseconds);
            }
        }

        try
        {
            // ISS-010 (task 078): externality is resolved lazily — only when the entity filter names a
            // communication-family table or a family hit comes back — so every other search is byte-identical.
            // Task 130-0b: the classification is kept whole, so the invoice-family seam gets the caller's systemuser from it.
            CallerExternalityVerdict? verdict = null;
            async Task<CallerExternalityVerdict> ClassifyCallerAsync() =>
                verdict ??= await CallerExternality.ClassifyCallerAsync(
                    _httpContextAccessor.HttpContext?.User, _callerResolver, _identityResolver, cancellationToken).ConfigureAwait(false);
            async Task<bool> IsExternalCallerAsync() => (await ClassifyCallerAsync().ConfigureAwait(false)).IsExternal;

            if (entityFilter.Exists(ExternalCallerCommunicationGuard.IsCommunicationFamily) &&
                await IsExternalCallerAsync().ConfigureAwait(false))
            {
                // Removed silently (no warning reveals it). A filter that named ONLY family tables makes no search
                // call at all — never an unscoped search.
                entityFilter.RemoveAll(ExternalCallerCommunicationGuard.IsCommunicationFamily);
                _logger.LogInformation(
                    "[dataverse.search_data] " + ExternalCallerCommunicationGuard.LogEvent + " entity={Entity} reason={Reason} decisionId={DecisionId}",
                    ExternalCallerCommunicationGuard.FamilyPrefix + "*", "family_filter_removed", context.DecisionId);
                if (entityFilter.Count == 0)
                {
                    stopwatch.Stop();
                    return Completed(context, tool, query.Length, "(none)", new List<object>(), new List<ToolResultCitation>(),
                        warnings, startedAt, stopwatch.ElapsedMilliseconds);
                }
            }

            // Dataverse Search API v2 — executes under the USER's OBO token; results respect
            // the user's security roles and row-level security (Dataverse-enforced).
            var requestBody = new Dictionary<string, object?>
            {
                ["search"] = query,
                ["top"] = SearchTop
            };
            if (entityFilter.Count > 0)
            {
                // v2.0 contract: entities is a JSON-array-as-string.
                requestBody["entities"] = JsonSerializer.Serialize(entityFilter);
            }

            var response = await _dataverse.PostAsync(
                "/api/search/v2.0/query",
                JsonSerializer.Serialize(requestBody),
                cancellationToken).ConfigureAwait(false);

            // G-P3 UAT round-1 H8: when a SCOPED query fails (typically an entity filter the
            // Search API rejects — a name that is not a search-enabled table), retry ONCE
            // without the filter instead of failing the whole search. This is exactly the
            // recovery the model attempted manually in the incident transcript ("retry
            // without the scope limitation") — doing it deterministically server-side turns
            // a user-visible "technical issue" into a working (broader) search + warning.
            if (!response.IsSuccess &&
                response.ErrorCode != DataverseUserClientErrorCodes.NotFound &&
                entityFilter.Count > 0)
            {
                _logger.LogWarning(
                    "[dataverse.search_data][H8] scoped search rejected by the Search API " +
                    "(errorCode={ErrorCode}, entityFilter={EntityFilter}); retrying once without the entity filter. " +
                    "decisionId={DecisionId}",
                    response.ErrorCode,
                    string.Join(",", entityFilter),
                    context.DecisionId);
                warnings.Add(
                    $"The scope filter ({string.Join(", ", entityFilter)}) was rejected by the search service " +
                    "(entries must be search-enabled table logical names, e.g. sprk_matter); the search ran " +
                    "across all search-enabled tables instead.");

                requestBody.Remove("entities");
                entityFilter.Clear();
                response = await _dataverse.PostAsync(
                    "/api/search/v2.0/query",
                    JsonSerializer.Serialize(requestBody),
                    cancellationToken).ConfigureAwait(false);
            }

            if (!response.IsSuccess)
            {
                // A 404 from the search endpoint means Dataverse Search is not provisioned in
                // the environment — a dependency problem, not a data problem.
                if (response.ErrorCode == DataverseUserClientErrorCodes.NotFound)
                {
                    return Error(tool,
                        "Dataverse Search is not enabled in this environment; dataverse.search_data is unavailable. " +
                        "Use dataverse.read_query for structured lookups instead.",
                        ToolErrorCodes.DependencyUnavailable, startedAt);
                }
                return MapClientError(tool, response, startedAt);
            }

            var results = new List<object>();
            var citations = new List<ToolResultCitation>();
            var droppedHits = 0;
            var hiddenDocumentIds = new List<Guid>();
            var hiddenDerivedSources = new List<Guid>();
            var hiddenInvoiceFamilyRows = 0;
            var hiddenInvoiceLinkedRows = 0;
            var hiddenByVisibility = 0;
            var blankedRootLinkHits = 0;
            DocumentNarrowingResult? narrowing = null;
            var value = FindResultsArray(response.Body);
            if (value is { } resultsArray)
            {
                var hits = new List<(JsonElement Hit, string EntityName, Guid RecordId)>();
                foreach (var hit in resultsArray.EnumerateArray())
                {
                    var entityName = GetString(hit, "entityname") ?? GetString(hit, "EntityName");
                    var objectIdRaw = GetString(hit, "objectid") ?? GetString(hit, "ObjectId") ?? GetString(hit, "id") ?? GetString(hit, "Id");
                    if (entityName is null || !Guid.TryParse(objectIdRaw, out var recordId)
                        || ToolExcludedTables.Contains(entityName))
                    {
                        continue;
                    }

                    // ISS-010 (task 078): an external caller gets no communication-family hit, whatever the filter was
                    // (the H8 unscoped retry included).
                    if (ExternalCallerCommunicationGuard.IsCommunicationFamily(entityName) &&
                        await IsExternalCallerAsync().ConfigureAwait(false))
                    {
                        droppedHits++;
                        continue;
                    }

                    hits.Add((hit, entityName, recordId));
                }

                // ISS-010 review round 1 (F1), task 188 (D7, #2126): for an external caller, a sprk_document hit THE external
                // document predicate hides is dropped silently (same posture as family hits). The hit documents are read by id
                // APP-ONLY (main-session decision 2026-10-20), then the predicate's own batched reads; a document that does
                // not come back is dropped; a fault throws into the error result below (no data).
                var documentIds = hits
                    .Where(h => ExternalCallerCommunicationGuard.IsDocumentTable(h.EntityName))
                    .Select(h => h.RecordId)
                    .ToList();
                if (documentIds.Count > 0 && await IsExternalCallerAsync().ConfigureAwait(false))
                {
                    narrowing = await _narrowDocuments(documentIds, cancellationToken).ConfigureAwait(false);
                }

                // Task 188 round 3 slice C: for an external caller, a hit on a table that derives from a document
                // (sprk_analysis; sprk_analysisoutput through its analysis) is dropped silently when its source document is
                // hidden or cannot be decided. The hits' source links are read BY ID as the user (one batched read per table
                // and level), then the hide-only overload decides every source document of the page APP-ONLY in ONE call.
                // A hit with no source document is unaffected. A fault throws into the error result below (no data).
                var derivedSources = new Dictionary<string, IReadOnlyDictionary<Guid, IReadOnlyList<Guid>>>(StringComparer.OrdinalIgnoreCase);
                IReadOnlySet<Guid>? hiddenSources = null;
                var derivedHits = hits.Where(h => ExternalCallerCommunicationGuard.IsDocumentDerivedTable(h.EntityName)).ToList();
                if (derivedHits.Count > 0 && await IsExternalCallerAsync().ConfigureAwait(false))
                {
                    foreach (var table in derivedHits.GroupBy(h => h.EntityName, StringComparer.OrdinalIgnoreCase))
                    {
                        derivedSources[table.Key] = await ExternalCallerCommunicationGuard.ReadSourceDocumentIdsAsync(
                            _dataverse, table.Key, table.Select(h => h.RecordId).ToList(), cancellationToken).ConfigureAwait(false);
                    }

                    hiddenSources = await _narrowDocuments.HiddenDocumentIdsAsync(
                        derivedSources.Values.SelectMany(sources => sources.Values.SelectMany(documents => documents)), cancellationToken)
                        .ConfigureAwait(false);
                }

                // ebilling-r1 task 098 ((a')): for an external caller, an invoice-family hit whose invoice the predicate hides
                // (or cannot decide) is dropped silently. One hide-only app-only call per family table on the page; a fault
                // throws into the error result below (no data).
                // Task 130-0b step 2: a hit on a CHILD table with an invoice link (to-do, event, document, analysis, memo...) goes
                // through the same seam, which hides it when any invoice it links to is hidden (a fault there hides, never throws).
                // Task 130-0b step 3: a hit on a ROOT with an invoice link (today the work assignment) goes through the same seam with
                // the same caller, but is never dropped: for a root the seam's answer is the hits whose invoice link is not visible (or
                // cannot be decided; a fault counts as that), and such a hit is kept with its content blanked below.
                var hiddenFamily = new Dictionary<string, IReadOnlySet<Guid>>(StringComparer.OrdinalIgnoreCase);
                var familyHits = hits.Where(h => ExternalInvoiceVisibility.IsInvoiceFamilyTable(h.EntityName)
                    || ExternalInvoiceVisibility.IsInvoiceLinkedChildTable(h.EntityName)
                    || InvoiceLinks.IsRootWithInvoiceLink(h.EntityName)).ToList();
                if (familyHits.Count > 0 && await IsExternalCallerAsync().ConfigureAwait(false))
                {
                    // Task 130-0b: one caller for the tool call, so the caller's firms are read once for every family table.
                    var familyCaller = new InvoiceFamilyCaller((await ClassifyCallerAsync().ConfigureAwait(false)).SystemUserId);
                    foreach (var table in familyHits.GroupBy(h => h.EntityName, StringComparer.OrdinalIgnoreCase))
                    {
                        hiddenFamily[table.Key] = await _hideInvoiceFamily(
                            familyCaller, table.Key, table.Select(h => h.RecordId).Distinct().ToList(), cancellationToken).ConfigureAwait(false);
                    }
                }

                // uac-r2 task 191h (#2189, #2179 design §3.3): for an external caller, a hit on a root or lineage-child table that
                // THE external visibility predicate does not show (Hidden or Undecided: a Restricted root, an internal-only
                // communication or a hidden document it is filed under or about, through ANY registry lookup) is dropped silently,
                // on top of the checks above. One app-only call for the page; a decision that could not be made throws into the
                // error result below (no data).
                IReadOnlySet<(string Table, Guid Id)>? notVisibleHits = null;
                var guardedHits = hits.Where(h => ExternalCallerCommunicationGuard.IsVisibilityGuarded(h.EntityName)).ToList();
                if (guardedHits.Count > 0 && await IsExternalCallerAsync().ConfigureAwait(false))
                {
                    notVisibleHits = await ExternalCallerCommunicationGuard.NotVisibleRowsAsync(
                        _externalVisibility, guardedHits.Select(h => (h.EntityName, h.RecordId)), cancellationToken)
                        .ConfigureAwait(false);
                }

                foreach (var (hit, entityName, recordId) in hits)
                {
                    if (notVisibleHits is not null &&
                        ExternalCallerCommunicationGuard.IsVisibilityGuarded(entityName) &&
                        notVisibleHits.Contains((entityName.ToLowerInvariant(), recordId)))
                    {
                        hiddenByVisibility++;
                        continue;
                    }

                    var blankRootLink = false;
                    if (hiddenFamily.TryGetValue(entityName, out var hiddenRows) && hiddenRows.Contains(recordId))
                    {
                        if (InvoiceLinks.IsRootWithInvoiceLink(entityName))
                        {
                            // Task 130-0b step 3: a root is decided by its grant; the hit stays, its snippets do not (fail
                            // closed: a snippet may come from any matching field, so the whole content is blanked).
                            blankRootLink = true;
                            blankedRootLinkHits++;
                        }
                        else
                        {
                            if (ExternalInvoiceVisibility.IsInvoiceLinkedChildTable(entityName))
                                hiddenInvoiceLinkedRows++;
                            else
                                hiddenInvoiceFamilyRows++;
                            continue;
                        }
                    }

                    if (narrowing is not null &&
                        ExternalCallerCommunicationGuard.IsDocumentTable(entityName) &&
                        !narrowing.IsVisible(recordId))
                    {
                        hiddenDocumentIds.Add(recordId);
                        continue;
                    }

                    if (hiddenSources is not null &&
                        ExternalCallerCommunicationGuard.IsDocumentDerivedTable(entityName) &&
                        ExternalCallerCommunicationGuard.IsDerivedRowHidden(
                            recordId, derivedSources.GetValueOrDefault(entityName), hiddenSources,
                            out var source))
                    {
                        hiddenDerivedSources.Add(source);
                        continue;
                    }

                    double? score = null;
                    if (hit.TryGetProperty("@search.score", out var scoreProp) && scoreProp.ValueKind == JsonValueKind.Number)
                    {
                        score = scoreProp.GetDouble();
                    }

                    // GA search_data returns 'content' excerpts for file-column matches; the
                    // v2 search API surfaces highlights — forward when present (record text
                    // the USER is entitled to read; carried in Data, never logged).
                    string? matchedContent = null;
                    if (hit.TryGetProperty("highlights", out var highlights) && highlights.ValueKind == JsonValueKind.Object)
                    {
                        matchedContent = string.Join(" … ",
                            highlights.EnumerateObject()
                                .SelectMany(h => h.Value.ValueKind == JsonValueKind.Array
                                    ? h.Value.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString())
                                    : Enumerable.Empty<string?>())
                                .Where(s => !string.IsNullOrWhiteSpace(s))
                                .Take(3)!);
                        if (string.IsNullOrWhiteSpace(matchedContent)) matchedContent = null;
                    }

                    if (blankRootLink)
                    {
                        matchedContent = null;
                    }

                    results.Add(new
                    {
                        path = DataverseRecordCitations.RecordPath(entityName, recordId),
                        entity = entityName,
                        recordId = recordId.ToString("D"),
                        score,
                        content = matchedContent
                    });
                    citations.Add(DataverseRecordCitations.ForRecord(entityName, recordId));
                }
            }

            if (droppedHits > 0)
            {
                // ADR-015: entity + reason code only — never the query or hit content.
                _logger.LogInformation(
                    "[dataverse.search_data] " + ExternalCallerCommunicationGuard.LogEvent + " entity={Entity} reason={Reason} decisionId={DecisionId}",
                    ExternalCallerCommunicationGuard.FamilyPrefix + "*", "family_hits_dropped", context.DecisionId);
            }
            if (hiddenDocumentIds.Count > 0)
            {
                // ADR-015: entity + reason codes with counts only — never the query or hit content.
                _logger.LogInformation(
                    "[dataverse.search_data] " + ExternalCallerCommunicationGuard.LogEvent + " entity={Entity} reason={Reason} decisionId={DecisionId}",
                    ExternalCallerCommunicationGuard.DocumentTable,
                    narrowing!.HiddenSummary(hiddenDocumentIds), context.DecisionId);
            }
            if (hiddenInvoiceFamilyRows > 0)
            {
                // ADR-015: a reason code and a count only — never the query, ids or hit content.
                _logger.LogInformation(
                    "[dataverse.search_data] " + ExternalCallerCommunicationGuard.LogEvent + " entity={Entity} reason={Reason} decisionId={DecisionId}",
                    "invoice-family", $"invoice_hidden={hiddenInvoiceFamilyRows}", context.DecisionId);
            }
            if (hiddenInvoiceLinkedRows > 0)
            {
                // ADR-015: a reason code and a count only — never the query, ids or hit content.
                _logger.LogInformation(
                    "[dataverse.search_data] " + ExternalCallerCommunicationGuard.LogEvent + " entity={Entity} reason={Reason} decisionId={DecisionId}",
                    "invoice-linked", $"invoice_hidden={hiddenInvoiceLinkedRows}", context.DecisionId);
            }
            if (blankedRootLinkHits > 0)
            {
                // ADR-015: a reason code and a count only — never the query, ids or hit content.
                _logger.LogInformation(
                    "[dataverse.search_data] " + ExternalCallerCommunicationGuard.LogEvent + " entity={Entity} reason={Reason} decisionId={DecisionId}",
                    "root", $"root_invoice_link_blanked={blankedRootLinkHits}", context.DecisionId);
            }
            if (hiddenDerivedSources.Count > 0)
            {
                // ADR-015: reason codes with counts only — never the query, ids or hit content.
                _logger.LogInformation(
                    "[dataverse.search_data] " + ExternalCallerCommunicationGuard.LogEvent + " entity={Entity} reason={Reason} decisionId={DecisionId}",
                    "document-derived",
                    ExternalCallerCommunicationGuard.DerivedHiddenSummary(hiddenDerivedSources), context.DecisionId);
            }
            if (hiddenByVisibility > 0)
            {
                // ADR-015: a reason code and a count only — never the query, ids or hit content.
                _logger.LogInformation(
                    "[dataverse.search_data] " + ExternalCallerCommunicationGuard.LogEvent + " entity={Entity} reason={Reason} decisionId={DecisionId}",
                    "lineage", $"external_visibility_hidden={hiddenByVisibility}", context.DecisionId);
            }

            stopwatch.Stop();
            return Completed(context, tool, query.Length,
                entityFilter.Count > 0 ? string.Join(",", entityFilter) : "(all)",
                results, citations, warnings, startedAt, stopwatch.ElapsedMilliseconds);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Error(tool, "dataverse.search_data was cancelled.", ToolErrorCodes.Cancelled, startedAt);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "[dataverse.search_data] failed decisionId={DecisionId}: {ErrorType}",
                context.DecisionId, ex.GetType().Name);
            return Error(tool, "dataverse.search_data failed unexpectedly.", ToolErrorCodes.InternalError, startedAt);
        }
    }

    // ── helpers ───────────────────────────────────────────────────────────────

    /// <summary>The success result (and its ADR-015 telemetry line) — shared by the search path and the ISS-010
    /// "filter named only communication-family tables" path, so the two read identically to the model.</summary>
    private ToolResult Completed(
        ChatInvocationContext context, AnalysisTool tool, int queryLength, string entityFilterLabel,
        List<object> results, List<ToolResultCitation> citations, List<string> warnings,
        DateTimeOffset startedAt, long durationMs)
    {
        // ADR-015 / NFR-07: query LENGTH + entity filter + counts + duration ONLY.
        // NEVER the query text (user-authored) or result content.
        _logger.LogInformation(
            "[dataverse.search_data][ADR-015] queryLen={QueryLen} entityFilter={EntityFilter} results={ResultCount} decisionId={DecisionId} durationMs={DurationMs}",
            queryLength,
            entityFilterLabel,
            results.Count,
            context.DecisionId,
            durationMs);

        return ToolResult.Ok(
            HandlerId, tool.Id, tool.Name,
            data: new
            {
                tool = DataverseToolNames.SearchData,
                results,
                count = results.Count,
                citations = citations.Select(c => new { path = c.ChunkId, entity = c.SourceName })
            },
            summary: results.Count > 0
                ? $"Found {results.Count} matching record(s) visible to the current user. Use dataverse.describe on a result path to read the full record."
                : "No matching records were found (within the records visible to the current user).",
            confidence: 1.0,
            execution: Timed(startedAt),
            warnings: warnings) with
        {
            Metadata = citations.Count > 0
                ? new Dictionary<string, object?> { [ToolResultMetadataKeys.Citations] = citations }
                : null
        };
    }

    internal static bool TryParseArgs(string? argsJson, out string query, out string? scope, out string? error)
    {
        query = string.Empty;
        scope = null;
        error = null;

        if (string.IsNullOrWhiteSpace(argsJson))
        {
            error = "Tool arguments JSON is required (expected { \"query\": \"…\" }).";
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(argsJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                error = "Tool arguments must be a JSON object.";
                return false;
            }
            if (!doc.RootElement.TryGetProperty("query", out var queryProp) ||
                queryProp.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(queryProp.GetString()))
            {
                error = "Tool arguments must include a non-empty 'query' string (search keywords or phrase).";
                return false;
            }
            query = queryProp.GetString()!;

            if (doc.RootElement.TryGetProperty("scope", out var scopeProp) && scopeProp.ValueKind == JsonValueKind.String)
            {
                scope = scopeProp.GetString();
            }
            return true;
        }
        catch (JsonException ex)
        {
            error = $"Tool arguments JSON is malformed: {ex.Message}";
            return false;
        }
    }

    /// <summary>
    /// Locates the results array in a Dataverse Search API response. The v2.0 endpoint has
    /// shipped both <c>{"value":[…]}</c> and <c>{"response":{"value":[…]}}</c> shapes — accept
    /// either so a service-side format change degrades to empty results, not an exception.
    /// </summary>
    internal static JsonElement? FindResultsArray(JsonElement? body)
    {
        if (body is not { } root || root.ValueKind != JsonValueKind.Object) return null;

        if (root.TryGetProperty("value", out var direct) && direct.ValueKind == JsonValueKind.Array)
            return direct;

        if (root.TryGetProperty("response", out var nested))
        {
            if (nested.ValueKind == JsonValueKind.Object &&
                nested.TryGetProperty("value", out var nestedValue) && nestedValue.ValueKind == JsonValueKind.Array)
            {
                return nestedValue;
            }
            // Some SKUs return the nested response as a serialized JSON string.
            if (nested.ValueKind == JsonValueKind.String)
            {
                try
                {
                    using var doc = JsonDocument.Parse(nested.GetString()!);
                    if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                        doc.RootElement.TryGetProperty("value", out var stringValue) && stringValue.ValueKind == JsonValueKind.Array)
                    {
                        return stringValue.Clone();
                    }
                }
                catch (JsonException)
                {
                    return null;
                }
            }
        }
        return null;
    }

    /// <summary>
    /// G-P3 UAT round-1 H8 — maps the CANONICAL entity vocabulary the model naturally
    /// uses (matter / project / invoice, singular or plural — the same short forms
    /// <c>ChatHostContext</c>/<c>EntityTypeNormalizer</c> put in front of it) to the
    /// Dataverse table logical names the Search API requires. Unknown values pass
    /// through unchanged (already-correct logical names, future tables).
    /// </summary>
    internal static string ToTableLogicalName(string candidate) => candidate switch
    {
        "matter" or "matters" => "sprk_matter",
        "project" or "projects" => "sprk_project",
        "invoice" or "invoices" => "sprk_invoice",
        "document" or "documents" => "sprk_document",
        _ => candidate,
    };

    private ToolResult MapClientError(AnalysisTool tool, DataverseUserResponse response, DateTimeOffset startedAt) =>
        ToolResult.Error(HandlerId, tool.Id, tool.Name,
            response.ErrorMessage ?? "Dataverse request failed.",
            response.ErrorCode,
            Timed(startedAt));

    private ToolResult Error(AnalysisTool tool, string message, string code, DateTimeOffset startedAt) =>
        ToolResult.Error(HandlerId, tool.Id, tool.Name, message, code, Timed(startedAt));

    private static ToolExecutionMetadata Timed(DateTimeOffset startedAt) =>
        new() { StartedAt = startedAt, CompletedAt = DateTimeOffset.UtcNow };

    private static string? GetString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
}
