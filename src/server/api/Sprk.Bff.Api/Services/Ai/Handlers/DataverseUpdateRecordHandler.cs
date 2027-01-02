using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Ai.Handlers.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Records;

namespace Sprk.Bff.Api.Services.Ai.Handlers;

/// <summary>
/// Chat-side typed handler for the <c>dataverse.update_record</c> tool — updates one existing
/// row in a Dataverse table over the user-OBO Web API
/// (spaarke-ai-architecture-redesign-r1 task 009, FR-P0-07 write half).
/// </summary>
/// <remarks>
/// <para>
/// <b>ADR-039 contract freeze</b>: name + argument shape mirror the GA Dataverse MCP
/// <c>update_record</c> tool — <c>update_record(tablename, recordId, item)</c> with the same
/// <c>item</c> value contract as <c>create_record</c> (see
/// <see cref="DataverseWriteItemMapper"/>). See <see cref="DataverseToolNames"/> for the
/// frozen-name citation.
/// </para>
/// <para>
/// <b>Update-only</b>: the PATCH is issued with <c>If-Match: *</c> (see
/// <see cref="IDataverseUserClient.PatchAsync"/>) so a missing/invisible record yields the
/// user's own 404 instead of the Web API's default upsert-create.
/// </para>
/// <para>
/// <b>SIDE-EFFECT tool</b>: the <c>sprk_analysistool</c> row declares
/// <c>sprk_sideeffectclass = Write (100000001)</c>. The P2 confirmation gate (FR-P2-02,
/// task 031) gates by that declared class — NO gating/confirmation logic lives here.
/// </para>
/// <para>
/// <b>User-OBO (spec MUST rule)</b>: the caller's update executes through <see cref="IDataverseUserClient"/>
/// under the calling user's exchanged token; privilege-denied updates surface the user's own
/// access error. That is unchanged: no step of the caller's own write runs app-only.
/// </para>
/// <para>
/// <b>The "User-OBO ONLY" rule is AMENDED for ONE helper — owner decisions round 8 item 1 (2026-10-03), CLAUDE.md §6.5
/// path B</b> (unified-access-control-r2 task 156; the same reasoning as round 7 item 3, which amended the rule for the
/// two AI CREATE tools). An update can change what a to-do / event / communication / analysis is filed under, or the
/// matter / project of a record others are filed under, which leaves copies of that root stale. The core-ancestor
/// re-stamp is a SERVER-owned invariant written app-only (ADR-002 WP-1), and task 156 AC1 requires it IN THE SAME
/// OPERATION as the re-file. So, once the caller's PATCH has succeeded, the update (<see cref="RecordUpdateService"/>, since task 041) calls
/// <see cref="Sprk.Bff.Api.Services.Dataverse.CoreAncestorAfterWriteRestamp"/> inline. That helper is the re-stamp's ONLY app-only
/// dependency (the re-file step below is the other, owner round 13 item 7), and it is narrow by construction: its ONE member re-stamps the copies the write just moved and writes
/// only stamp columns, with values derived from the data (never a value from the caller). It exposes no Dataverse
/// client and holds no <see cref="IServiceProvider"/>, so nothing can be resolved through it; the app-only client the
/// re-stamp writes with stays private to <c>CoreAncestorRestamper</c>. The queued path this tool used before
/// (an enqueue onto <c>CoreAncestorRestampQueue</c>, run by the background job seconds later) is removed; the queue stays
/// for the storage resolver's stale refusals. Record: the task 156 note (owner round 8 section) and the task 156 POML
/// execution block.
/// </para>
/// <para>
/// <b>A RE-FILE re-derives the owner (unified-access-control-r2 task 146 r2, verifier item 2).</b> An update that sets or
/// clears a lookup to a project, matter, work assignment or another ownership parent on a CHILD table moves the row into
/// or out of that record. Its owner is re-derived through the one
/// <see cref="Sprk.Bff.Api.Services.Dataverse.IRecordOwnershipResolver.ReparentAsync"/>: the caller's PATCH (still run as
/// the caller — Dataverse authorizes it) is applied only once the owner is decided, then the owner is assigned in a
/// separate write and read back — the same re-file every other BFF writer makes. Before anything is decided, the caller
/// must see the row and hold AppendTo on each record it is moved under, so a refusal never answers questions about
/// records they cannot see. A row of any other table moved under a SECURE record is refused (it cannot be re-owned here).
/// The app-only steps are the resolver's reads, the owner assignment and, if that assignment fails, the restore of the
/// filing columns the PATCH moved (owner S1 / G5: "owned by the team, never the user"). <b>CLAUDE.md §6.5 PATH B — owner
/// round 13 item 7 (2026-10-03): "the update tool's re-file step is folded into ADR path B, as round 8 did for 156's
/// re-stamp."</b> spaarke-ai-architecture-redesign-r1 spec Amendment A-UAC146 now covers this step beside the two CREATE
/// tools; it supersedes the project-scoped path-A record (task 146 note §12c) for it. The caller's own PATCH stays
/// user-OBO; F3 on a move out of a secure root is asked AS THE CALLER (task 146 c1).
/// After whichever path wrote the caller's update (the re-file's PATCH or the plain PATCH), the task 156 re-stamp runs,
/// then the task 142 Assigned-To materializer (batch 4 integration).
/// <b>Also (unified-access-control-r2 task 158):</b>
/// (3) ACCEPTED (owner round 32, 2026-10-04 — unified-access-control-r2 task 158, owner rounds 6 and 31; the same reasoning
/// as (1) and (2), recorded as Amendment A-UAC158, an extension of A-UAC146, in spaarke-ai-architecture-redesign-r1's spec):
/// when the caller's own update files a work assignment or project under a SECURE matter or project, the record's recorded
/// creator is first checked against the No Access list of the record and of every secure parent (app-only reads; walled
/// or unverifiable refuses with nothing written), and after the caller's PATCH that record is secured in the same call
/// through <see cref="Sprk.Bff.Api.Services.Access.SecureRootFilingGate"/> — provisioning's own app-only steps, for the
/// person who created the record (never the caller's choice of anyone else); nothing of the caller's own write runs
/// app-only.
/// </para>
/// <para>
/// <b>ADR-015 / NFR-07</b>: telemetry carries table logical name, record id, column COUNT,
/// outcome, duration — never column values.
/// </para>
/// <para>
/// <b>A thin caller of <see cref="RecordUpdateService"/> (spaarkeai-mcp-bff-api-r3 task 041, spec FR-13; ADR-002 one owner).</b> Every
/// update rule this tool applied — the column checks before the confirm dialog, the inquiry To Do close refusal before it, and
/// every execute-time check, the caller's <c>If-Match: *</c> PATCH, its error mapping and the after-write steps described above —
/// now lives in that service, which the Copilot update tools share. This class parses the tool's arguments, calls the service with
/// <see cref="RecordUpdateConcurrency.ChatUnconditional"/> and maps its outcome onto the tool result, byte for byte as before
/// (the frozen-bytes tests of task 040).
/// </para>
/// </remarks>
public sealed partial class DataverseUpdateRecordHandler : IToolHandler
{
    private const string HandlerIdValue = nameof(DataverseUpdateRecordHandler);

    [GeneratedRegex(@"^[a-z][a-z0-9_]*\z")]
    private static partial Regex LogicalNameRegex();

    private readonly RecordUpdateService _updates;
    private readonly ILogger<DataverseUpdateRecordHandler> _logger;

    /// <param name="scopes">Task 142 (L1): the scope the Assigned-To materializer is resolved from after an update that
    /// wrote a root's "Assigned *" column. Optional for the same reason as on <c>DataverseCreateRecordHandler</c>.</param>
    /// <param name="appOnlyEntities">ebilling-r1 D-96: the app-only reader an invoice's lines are counted with when this tool
    /// moves an invoice to another core record (<c>OwnedChildWrite.RefileAsync</c>). Registered unconditionally by the host;
    /// optional so the test compositions keep compiling — absent, such a move fails closed.</param>
    /// <param name="directOwner">fm task 054 piece 3b: the step that returns an unfiled Direct message to the Direct team
    /// (<c>OwnedChildWrite.RefileAsync</c>). Registered by the host; absent, an unfiled communication keeps its owner.</param>
    /// <param name="requests">bff-performance-r1 task 011: the request whose table-metadata reads are shared
    /// (<see cref="CallerMetadataReadMemo"/>, read by <see cref="RecordUpdateService"/>). Registered by AddToolFramework (AddHttpContextAccessor); optional so a test
    /// composition keeps compiling — absent, each call keeps a memo of its own.</param>
    /// <param name="renewals">rules-engine task 405b: the renewals switch, for the renewal Task check
    /// (<see cref="Sprk.Bff.Api.Services.Rules.Execution.RenewalTaskCloseGuard"/>), which <see cref="RecordUpdateService"/> runs in its re-file.
    /// Registered by the host; absent, the check runs as if it were on.</param>
    /// <param name="releases">#4428: the rules release in force, for the same check. Registered by the host; absent, an engine Task that needs it is not completed.</param>
    public DataverseUpdateRecordHandler(
        IDataverseUserClient dataverse,
        Sprk.Bff.Api.Services.Dataverse.CoreAncestorAfterWriteRestamp restamp,
        ILogger<DataverseUpdateRecordHandler> logger,
        Sprk.Bff.Api.Services.Dataverse.IRecordOwnershipResolver ownership,
        Sprk.Bff.Api.Services.Access.SecureRootFilingGate rootFiling,
        IServiceScopeFactory? scopes = null,
        Spaarke.Dataverse.IGenericEntityService? appOnlyEntities = null,
        Sprk.Bff.Api.Services.Communication.Access.DirectMessageOwnerStep? directOwner = null,
        IHttpContextAccessor? requests = null,
        Microsoft.Extensions.Options.IOptions<Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip.IpRenewalsOptions>? renewals = null,
        Sprk.Bff.Api.Services.Rules.Closures.ClosureReleaseInForce? releases = null)
    {
        ArgumentNullException.ThrowIfNull(dataverse);
        ArgumentNullException.ThrowIfNull(restamp);
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        ArgumentNullException.ThrowIfNull(ownership);
        ArgumentNullException.ThrowIfNull(rootFiling);

        // Task 041: the ONE owner of the update rules, composed from this handler's own dependencies (the restamper, the ownership
        // resolver and the secure-root gate are registered unconditionally beside it — §10 F.1) and logging to this handler's
        // category, so the chat tool's log lines are unchanged. The Copilot update tools resolve the same service from DI.
        _updates = new RecordUpdateService(
            dataverse, restamp, logger, ownership, rootFiling, scopes, appOnlyEntities, directOwner, requests, renewals, releases);
    }

    /// <inheritdoc />
    public string HandlerId => HandlerIdValue;

    /// <inheritdoc />
    public ToolHandlerMetadata Metadata { get; } = new(
        Name: "Dataverse Update Record",
        // FR-A-01 (AIR2-020): mirror of the authored sprk_description in infra/dataverse/sprk_analysistool-dataverse-update-record-row.json — keep byte-equal; edit the JSON, not this literal.
        Description: @"Updates columns on one existing Dataverse record under the calling user's permissions. Call dataverse.describe first if the table's schema is unknown — do NOT guess column logical names from display names. Only the columns present in 'item' are changed. Values: strings/numbers/booleans for simple fields; numeric option values for choice columns; comma-separated numeric values for multi-select choice; lookup fields as {""relatedTable"": ""..."", ""recordId"": ""guid""}. Update-only: a record that does not exist or is not visible to the user fails with not-found — it is never created. WRITE tool: executes with the user's own privileges. Spaarke entity map: 'matter' = sprk_matter (name column sprk_mattername), 'project' = sprk_project (sprk_projectname), 'document' = sprk_document (sprk_documentname); people = contact, companies = account.",
        Version: "1.0.0",
        SupportedInputTypes: new[] { "text/plain" },
        Parameters: new[]
        {
            new ToolParameterDefinition(
                "tablename",
                "The logical (schema) name of the table to update a record in (e.g. 'account', 'sprk_event').",
                ToolParameterType.String,
                Required: true),
            new ToolParameterDefinition(
                "recordId",
                "The GUID of the record to update.",
                ToolParameterType.String,
                Required: true),
            new ToolParameterDefinition(
                "item",
                "Properties to update as key-value pairs. Keys are column logical names from dataverse.describe. " +
                "Values: strings, numbers, or booleans for simple fields. For lookup/customer fields use an object: " +
                "{\"relatedTable\": \"account\", \"name\": \"Contoso Ltd\", \"recordId\": \"guid\"} (recordId required " +
                "on this transport). For choice fields use the numeric option value. For multi-select choice use " +
                "comma-separated values like \"100000002,100000004\".",
                ToolParameterType.Object,
                Required: true)
        });

    /// <inheritdoc />
    public IReadOnlyList<ToolType> SupportedToolTypes { get; } = new[] { ToolType.Custom };

    /// <inheritdoc />
    public InvocationContextKind SupportedInvocationContexts => InvocationContextKind.Chat;

    /// <inheritdoc />
    public ToolValidationResult Validate(ToolExecutionContext context, AnalysisTool tool) =>
        ToolValidationResult.Failure(
            "DataverseUpdateRecordHandler is chat-context-only (agent-loop tool). Playbook-context invocation is unsupported.");

    /// <inheritdoc />
    public Task<ToolResult> ExecuteAsync(ToolExecutionContext context, AnalysisTool tool, CancellationToken cancellationToken) =>
        Task.FromResult(ToolResult.Error(
            HandlerId, tool.Id, tool.Name,
            "DataverseUpdateRecordHandler is chat-context-only (agent-loop tool). Playbook-context invocation is unsupported.",
            ToolErrorCodes.ValidationFailed));

    /// <inheritdoc />
    public ToolValidationResult ValidateChat(ChatInvocationContext context, AnalysisTool tool)
    {
        if (string.IsNullOrWhiteSpace(context.TenantId))
            return ToolValidationResult.Failure("TenantId is required.");

        if (!TryParseArgs(context.ToolArgumentsJson, out var tablename, out _, out var item, out var error))
            return ToolValidationResult.Failure(error!);

        // The update's column checks (RecordUpdateService.CheckColumns: fixed after create, changed only by its writer, writer-only
        // columns) are asked here too, so a proposal naming one is refused before the confirm dialog and never suspends;
        // ExecuteChatAsync asks again, in the same words.
        return RecordUpdateService.CheckColumns(tablename, item) is { } refusal
            ? ToolValidationResult.Failure(refusal.Message)
            : ToolValidationResult.Success();
    }

    /// <inheritdoc />
    /// <remarks>
    /// DI-181 (#3291): the read-needing refusal <see cref="ValidateChat"/> cannot make — closing the "Record the outcome" To Do of an
    /// OPEN budget inquiry — asked before the confirm dialog, as the caller, by <see cref="RecordUpdateService.RefuseBeforeConfirmAsync"/>
    /// (the same check, in the same words, as the post-confirm write). Nothing is written here.
    /// </remarks>
    public async ValueTask<ToolValidationResult> ValidateChatBeforeConfirmAsync(
        ChatInvocationContext context, AnalysisTool tool, CancellationToken cancellationToken)
    {
        if (!TryParseArgs(context.ToolArgumentsJson, out var tablename, out var recordId, out var item, out _))
        {
            return ToolValidationResult.Success();
        }

        return await _updates.RefuseBeforeConfirmAsync(tablename, recordId, item, cancellationToken).ConfigureAwait(false) is { } refusal
            ? ToolValidationResult.Failure(refusal)
            : ToolValidationResult.Success();
    }

    /// <summary>The chat tool's wording of <see cref="Sprk.Bff.Api.Services.RecordCreation.RecordTableRules.RefuseWriterOnlyTableUpdate"/>
    /// (owned by <see cref="RecordUpdateService.ChangedOnlyByItsWriterChatMessage"/>).</summary>
    internal static string ChangedOnlyByItsWriterChatMessage(string tablename) =>
        RecordUpdateService.ChangedOnlyByItsWriterChatMessage(tablename);

    /// <inheritdoc />
    public async Task<ToolResult> ExecuteChatAsync(
        ChatInvocationContext context,
        AnalysisTool tool,
        CancellationToken cancellationToken)
    {
        var startedAt = DateTimeOffset.UtcNow;
        var stopwatch = Stopwatch.StartNew();

        if (!TryParseArgs(context.ToolArgumentsJson, out var tablename, out var recordId, out var item, out var parseError))
        {
            return Error(tool, parseError!, ToolErrorCodes.ValidationFailed, startedAt);
        }

        try
        {
            // Task 041: every update rule and the caller's If-Match: * PATCH are RecordUpdateService's (see the class remarks).
            var outcome = await _updates.ApplyAsync(
                    new RecordUpdateRequest(tablename, recordId, item, context.UserId, context.DecisionId),
                    RecordUpdateConcurrency.ChatUnconditional, cancellationToken)
                .ConfigureAwait(false);

            return LogOutcome(context, tablename, recordId, ToToolResult(tool, tablename, recordId, outcome, startedAt), stopwatch);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Error(tool, "dataverse.update_record was cancelled.", ToolErrorCodes.Cancelled, startedAt);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "[dataverse.update_record] failed decisionId={DecisionId}: {ErrorType}",
                context.DecisionId, ex.GetType().Name);
            return Error(tool, "dataverse.update_record failed unexpectedly.", ToolErrorCodes.InternalError, startedAt);
        }
    }

    /// <summary>The service's outcome as this tool's result: the success results below, or the refusal's words and reason code.</summary>
    private ToolResult ToToolResult(
        AnalysisTool tool, string tablename, Guid recordId, RecordUpdateOutcome outcome, DateTimeOffset startedAt) =>
        outcome.Kind switch
        {
            RecordUpdateOutcomeKind.Written => Updated(tool, tablename, recordId, outcome.Item!, startedAt),
            RecordUpdateOutcomeKind.NothingToWrite => NothingToWrite(tool, tablename, recordId, startedAt),
            _ => ToolResult.Error(HandlerId, tool.Id, tool.Name, outcome.Message!, outcome.ReasonCode, Timed(startedAt)),
        };

    /// <summary>Review R2: the success result for an update whose only columns were the search index, which the server sets (FR-38) —
    /// nothing was written, and the model is told why.</summary>
    private ToolResult NothingToWrite(AnalysisTool tool, string tablename, Guid recordId, DateTimeOffset startedAt) =>
        ToolResult.Ok(
            HandlerId, tool.Id, tool.Name,
            data: new
            {
                tool = DataverseToolNames.UpdateRecord,
                tablename,
                recordId = recordId.ToString("D"),
                path = DataverseRecordCitations.RecordPath(tablename, recordId),
                columnsUpdated = Array.Empty<string>(),
                columnCount = 0
            },
            summary: $"Nothing to update on record {recordId:D} in '{tablename}': the search index is set by the server, so it was left as it is.",
            confidence: 1.0,
            execution: Timed(startedAt));

    /// <summary>The tool's success result for an update that was written.</summary>
    private ToolResult Updated(
        AnalysisTool tool, string tablename, Guid recordId, DataverseWriteItemMapper.MappedItem item, DateTimeOffset startedAt) =>
        ToolResult.Ok(
            HandlerId, tool.Id, tool.Name,
            data: new
            {
                tool = DataverseToolNames.UpdateRecord,
                tablename,
                recordId = recordId.ToString("D"),
                path = DataverseRecordCitations.RecordPath(tablename, recordId),
                columnsUpdated = item.Columns,
                columnCount = item.Columns.Count
            },
            summary: $"Updated {item.Columns.Count} column(s) on record {recordId:D} in '{tablename}' (under the calling user's permissions).",
            confidence: 1.0,
            execution: Timed(startedAt)) with
        {
            Metadata = new Dictionary<string, object?>
            {
                [ToolResultMetadataKeys.Citations] = new[] { DataverseRecordCitations.ForRecord(tablename, recordId) },
                // R4-6/R4-3 (2026-07-07): user-facing outcome + record reference for the
                // gate-resume transcript message and its clickable MDA link.
                [ToolResultMetadataKeys.UserSummary] =
                    $"Record updated in '{tablename}' ({item.Columns.Count} column(s) changed).",
                [ToolResultMetadataKeys.CreatedRecord] = new ToolCreatedRecord(tablename, recordId)
            }
        };

    // ── helpers ───────────────────────────────────────────────────────────────

    private ToolResult LogOutcome(ChatInvocationContext context, string tablename, Guid recordId, ToolResult result, Stopwatch stopwatch)
    {
        stopwatch.Stop();
        // ADR-015 / NFR-07: entity + record id + outcome + duration + deterministic IDs only.
        _logger.LogInformation(
            "[dataverse.update_record][ADR-015] entity={Entity} recordId={RecordId} outcome={Outcome} decisionId={DecisionId} durationMs={DurationMs}",
            tablename, recordId, result.Success ? "ok" : result.ErrorCode, context.DecisionId, stopwatch.ElapsedMilliseconds);
        return result;
    }

    private ToolResult Error(AnalysisTool tool, string message, string code, DateTimeOffset startedAt) =>
        ToolResult.Error(HandlerId, tool.Id, tool.Name, message, code, Timed(startedAt));

    private static ToolExecutionMetadata Timed(DateTimeOffset startedAt) =>
        new() { StartedAt = startedAt, CompletedAt = DateTimeOffset.UtcNow };

    internal static bool TryParseArgs(string? argsJson, out string tablename, out Guid recordId, out JsonElement item, out string? error)
    {
        tablename = string.Empty;
        recordId = Guid.Empty;
        item = default;
        error = null;

        if (string.IsNullOrWhiteSpace(argsJson))
        {
            error = "Tool arguments JSON is required (expected { \"tablename\": \"…\", \"recordId\": \"…\", \"item\": { … } }).";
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

            if (!doc.RootElement.TryGetProperty("tablename", out var tableProp) ||
                tableProp.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(tableProp.GetString()))
            {
                error = "Tool arguments must include a non-empty 'tablename' string (the table's logical name).";
                return false;
            }
            tablename = tableProp.GetString()!.Trim().ToLowerInvariant();
            if (!LogicalNameRegex().IsMatch(tablename))
            {
                error = $"'{tablename}' is not a valid table logical name.";
                return false;
            }
            if (ToolExcludedTables.Contains(tablename))
            {
                error = ToolExcludedTables.RefusalMessage;
                return false;
            }

            if (!doc.RootElement.TryGetProperty("recordId", out var idProp) ||
                idProp.ValueKind != JsonValueKind.String ||
                !Guid.TryParse(idProp.GetString(), out recordId))
            {
                error = "Tool arguments must include a 'recordId' GUID.";
                return false;
            }

            if (!doc.RootElement.TryGetProperty("item", out var itemProp) || itemProp.ValueKind != JsonValueKind.Object)
            {
                error = "Tool arguments must include an 'item' object of column logical names to values.";
                return false;
            }
            item = itemProp.Clone();
            return true;
        }
        catch (JsonException ex)
        {
            error = $"Tool arguments JSON is malformed: {ex.Message}";
            return false;
        }
    }
}
