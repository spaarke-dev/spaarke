using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Decisions;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Documents;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Documents;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Records;

namespace Sprk.Bff.Api.Api.Mcp.LegalOperations.Records;

// =====================================================================================================================
// spaarkeai-mcp-bff-api-r3 task 026 (spec FR-06, FR-15 b/d, NFR-04, NFR-05; ADR-002, ADR-009, ADR-015, ADR-028 A10, ADR-044).
//
// PLACEMENT JUSTIFICATION (CLAUDE.md section 10; .claude/constraints/bff-extensions.md; spec "Placement & New Components"). A thin
// app-only MCP adapter inside the BFF on the existing /mcp/legal-operations host, over services that already exist: the child-records
// route's create (ChildRecordEndpoints.CreateAsCallerAsync -> RecordCreationService.CreateAsync), the staged-file save (task 022,
// StagedDocumentPersistService), the draft store (task 011) and the retry key (McpIdempotency). No package, no DI registration (found by
// [McpArea]), no background work, no AI-internal type.
//
// COMPONENT JUSTIFICATION (CLAUDE.md section 11).
//   Existing: the child-records route (POST /api/v1/child-records/{table}, the Console wizards' create), spaarke_send_email (an app-only
//     write behind a widget, fail-closed retry key), RecordDraftStore, StagedDocumentPersistService.
//   Extension: the route's request build is shared (CreateAsCallerAsync), so this tool copies no check; it adds only the draft re-read,
//     the file saves after the create, the draft delete and the widget's result.
//   Cost of doing nothing: pressing Create in the Copilot create widget creates nothing, so no matter or project is ever created from
//     Copilot (FR-06, success criteria 1-2), and Cancel leaves the staged files in the cache for 4 hours (FR-15 b).
// =====================================================================================================================

/// <summary>
/// <c>spaarke_commit_record_create</c> (FR-06, FR-15 b): what the record create widget calls when the user presses Create (action
/// <c>commit</c>, the default) or Cancel (action <c>discard</c>). App-only (<c>_meta.ui.visibility</c> exactly <c>["app"]</c>): the model
/// never calls it.
/// </summary>
/// <remarks>
/// <para><b>As the caller (ADR-028 A10, FR-06 d, FR-15 d).</b> No signed-in caller (or no <c>tid</c>/<c>oid</c>) is
/// <c>UserContextRequired</c> before anything is read. The draft is read under the verified token's <c>tid</c> + <c>oid</c> + draft id
/// (<see cref="RecordDraftStore.GetAsync"/>): another caller's, another tenant's, an expired or an unknown draft is
/// <see cref="RecordDraftStore.NotFoundReasonCode"/> and nothing is written. The table is the DRAFT's record type, never an argument.</para>
/// <para><b>The create is the route's (ADR-002, FR-06).</b> <see cref="ChildRecordEndpoints.CreateAsCallerAsync"/>: the very request
/// <c>POST /api/v1/child-records/{table}</c> builds for the same Web API payload (the table accept-list, the inferred field-mapping source
/// read as the caller, the create's access window, the request's metadata and owner memos, the correlation id,
/// <see cref="RecordCreationPrincipal.ForCaller"/>), with no mapping source named (the widget has no Associate-To step) and no secure intent
/// (out of scope). Nothing decided at staging is trusted: the service decides privilege, AppendTo on each bound record, the lookups and the
/// columns again (<see cref="RecordTableRules"/> refuses writer-only and server-owned columns). A refusal is the route's <c>reasonCode</c>
/// (<see cref="RecordToolSupport.CreateRefusalError"/>) with fixed words; nothing is created and the draft is kept.</para>
/// <para><b>After the create (FR-06 b, f; FR-15 b).</b> Each staged file is read from the draft and saved, one after the other (the service
/// keeps per-request state), through <see cref="StagedDocumentPersistService.SaveAsync"/> against the new record: uploaded to the record's
/// container, a <c>sprk_document</c> linked to it, indexing and the profile queued. A file that is not saved is a warning and the record
/// stands. Then the draft and its files are deleted; a delete that fails is logged, not returned (the draft lapses in 4 hours). Both run
/// with <see cref="CancellationToken.None"/>: the record exists, so the files follow it even if the widget has gone.</para>
/// <para><b>Once per draft (FR-06 c).</b> <see cref="McpIdempotency"/> keyed by the DRAFT id (per caller), FAIL CLOSED with a pending entry
/// (as <c>spaarke_send_email</c>): a draft is created at most once, whatever <c>idempotencyKey</c> each press sends, so a double press (two
/// keys) cannot create two records while the first is still saving files. The key lives in the same cache as the draft, so failing closed
/// costs no availability the draft has not already lost. The same draft and payload from the same caller answer the first record (its
/// number and title read again as the caller) and create nothing; another payload for a draft already created is
/// <see cref="McpIdempotency.KeyReused"/>. A refusal keeps nothing, so a corrected payload can be committed. A create whose outcome is unknown
/// (the service threw: the one write may have happened) keeps the draft answering <see cref="OutcomeUnknownReasonCode"/>, never a second
/// create. <c>idempotencyKey</c> is accepted (the widget's per-press key) and not needed.</para>
/// <para><b>Discard (FR-15 b), serialised with the commit.</b> Deletes the caller's draft and its staged files; nothing is written to
/// Dataverse or SPE. Another caller's, another tenant's or an expired draft is not found. Discard runs through the SAME key as the commit
/// (the draft id, per caller; one entry type, <see cref="RetryEntry"/>), so the two never overlap: while a commit holds the key (the create
/// and the file saves) discard is refused and deletes nothing; after a commit that created the record it answers
/// <see cref="AlreadyCreatedReasonCode"/> and deletes nothing; after a commit whose outcome is unknown it deletes the draft and says it could
/// not be confirmed whether the record was created; a commit after a discard is not found. A repeated discard answers success. Every call
/// on one draft carries the draft-wide fingerprint, so the entry's kind (not a fingerprint mismatch) decides each answer; a commit's
/// payload fingerprint is kept inside its entry.</para>
/// <para><b>Result (ADR-015, ADR-044).</b> <c>structuredContent</c> <c>{ id, number, title, consoleLink, warnings }</c> (bare lowercase
/// GUIDs) for the widget; the <c>content</c> text names the record type, the number and counts only. Logs carry the tool, outcome or reason
/// code, latency, file count, byte sizes and the correlation id; never a field value or a file name (NFR-05).</para>
/// </remarks>
[McpArea(McpEndpoints.LegalOperationsArea)]
[Authorize]
internal sealed class CommitRecordCreateTool : McpToolDefinition
{
    internal const string ToolName = "spaarke_commit_record_create";

    internal const string DraftIdArgument = GetRecordDraftTool.DraftIdArgument;
    internal const string ActionArgument = "action";
    internal const string PayloadArgument = "payload";
    internal const string IdempotencyKeyArgument = McpToolAuthorization.IdempotencyKeyArgument;

    internal const string CommitAction = "commit";
    internal const string DiscardAction = "discard";

    /// <summary>The <c>reasonCode</c> of a create whose outcome is unknown (the service threw after the decision): kept under the key.</summary>
    internal const string OutcomeUnknownReasonCode = "record.create_outcome_unknown";

    /// <summary>The <c>reasonCode</c> of a discard of a draft whose record was already created: nothing was deleted.</summary>
    internal const string AlreadyCreatedReasonCode = "record.already_created";

    /// <summary>The <c>reasonCode</c> of a commit the caller ended before the create started: nothing was created, the draft is kept.</summary>
    internal const string CommitCancelledReasonCode = "record.commit_cancelled";

    /// <summary>
    /// The deadline of the create and the file saves, on a token of their own (never the caller's: a caller who goes away must not
    /// strand a half-run commit). The create and the saves are not otherwise bounded as a whole: each call has only its HttpClient's
    /// timeout (the caller's Dataverse client and the app-only Dataverse client: .NET's default 100 s, no retry; Graph: 30 s across all
    /// attempts, <c>GraphResilience:TimeoutSeconds</c>), and a create plus five saves is dozens of calls. When it passes, a create in
    /// flight is cancelled and answers <see cref="OutcomeUnknownReasonCode"/> (the one write may have happened; the key keeps it), and a
    /// file whose save has not started is a warning on the created record. A save that has started is never cancelled by it (it runs on
    /// <see cref="CancellationToken.None"/>): cancelling the upload PUT after Graph committed the item would leave an SPE file with no
    /// document row. NFR-01's bound is 30 s, so 4 minutes only trips on a degraded dependency.
    /// </summary>
    internal static readonly TimeSpan CommitDeadline = TimeSpan.FromMinutes(4);

    /// <summary>
    /// How long a commit holds its key. After <see cref="CommitDeadline"/> the tail is: the after-create work of the create itself
    /// (<c>RecordCreationService.AfterCreateAsync</c>: restamp, shares, team and grant enqueues, which run on None), at most one file
    /// save that had already started (upload, document row, attach, index and profile queues: it runs on None, each call bounded only by
    /// its client's timeout: Dataverse 100 s, Graph 30 s), then the draft delete and the result's card read (one 100 s read). The
    /// realistic tail is well under 3 min (calls answer in seconds), so 4 min + the tail is under 7 min and the lock is 15 min: that is
    /// margin, not proof, because no call in the tail has a hard whole-tail bound. If something did outlive it, a retry would find the
    /// pending entry with the lock gone and answer <see cref="OutcomeUnknownReasonCode"/> (never a second create), and the commit's own
    /// entry would replace the pending one when it finished.
    /// </summary>
    internal static readonly TimeSpan CommitLockDuration = TimeSpan.FromMinutes(15);

    internal const string RetryResource = "mcp-commit-record-create";
    internal const string LockResource = "mcp-commit-record-create-lock";

    private static readonly McpIdempotencyScope CommitScope = new(ToolName, RetryResource, LockResource);

    private static readonly string[] Arguments = [DraftIdArgument, ActionArgument, PayloadArgument, IdempotencyKeyArgument];

    /// <summary>The fields read back for the result (as the caller), from the record type's field set.</summary>
    private static readonly string[] ResultKeys = ["number", "title"];

    internal static McpToolError DraftNotFound => GetRecordDraftTool.NotFound;

    /// <summary>The caller went away before the create started: nothing was created and the draft is kept.</summary>
    internal static McpToolError NotStarted { get; } = new(
        CommitCancelledReasonCode,
        "The request ended before the record was created, so nothing was created. The draft is kept.",
        StatusCodes.Status499ClientClosedRequest);

    internal static McpToolError DraftUnavailable { get; } = new(
        RecordDraftStore.UnavailableReasonCode,
        "The draft could not be read just now, so nothing was created. Try again shortly.",
        StatusCodes.Status503ServiceUnavailable);

    internal const string Description =
        "Use for: the Spaarke create window only. It creates the matter or project of a staged draft when the user presses Create "
        + "(action commit, with the form's values as payload), or discards the draft when the user cancels (action "
        + "discard). Not for: the model; starting a create (use spaarke_create_record); changing an existing record.";

    private static readonly JsonElement InputSchema = JsonSerializer.SerializeToElement(new JsonObject
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            [DraftIdArgument] = new JsonObject { ["type"] = "string", ["description"] = "The draft's id (spaarke_create_record's draftId)." },
            [ActionArgument] = new JsonObject
            {
                ["type"] = "string",
                ["enum"] = new JsonArray(CommitAction, DiscardAction),
                ["description"] = "commit (the default) creates the record; discard deletes the draft and creates nothing.",
            },
            [PayloadArgument] = new JsonObject
            {
                ["type"] = "object",
                ["description"] = "commit only: the record's Web API payload, as the Create wizard posts it to the child-records route.",
            },
            [IdempotencyKeyArgument] = new JsonObject
            {
                ["type"] = "string",
                ["maxLength"] = CreateRecordTool.IdempotencyKeyMaxLength,
                ["description"] = "Optional: the widget's retry key. A draft is created at most once whatever key is sent.",
            },
        },
        ["required"] = new JsonArray(DraftIdArgument),
        ["additionalProperties"] = false,
    });

    public override McpServerTool Create(IServiceProvider services)
    {
        var tool = McpServerTool.Create(
            CommitAsync,
            new McpServerToolCreateOptions
            {
                Services = services,
                Name = ToolName,
                Title = "Create the matter or project",
                Description = Description,
                ReadOnly = false,
                Destructive = false,
                Idempotent = true,
                OpenWorld = false,
                Meta = PlanAndLookupToolSupport.AppOnlyMeta(),
            });

        tool.ProtocolTool.InputSchema = InputSchema;
        return tool;
    }

    /// <summary>The handler the SDK binds: <see cref="RunAsync"/> inside the one per-call telemetry line (rows = 1 for a success).</summary>
    internal static Task<CallToolResult> CommitAsync(
        RequestContext<CallToolRequestParams> request,
        IHttpContextAccessor accessor,
        ITenantCache cache,
        RecordCreationService recordCreation,
        RecordDraftStore drafts,
        StagedDocumentPersistService persist,
        IDataverseUserClient user,
        IOptions<DataverseOptions> dataverse,
        TimeProvider time,
        ILogger<CommitRecordCreateTool> logger,
        CancellationToken cancellationToken) =>
        DecisionToolCall.LogAroundAsync(
            logger, time, ToolName, accessor.HttpContext,
            () => RunAsync(
                request.Params?.Arguments, accessor.HttpContext, cache, recordCreation, drafts, persist.SaveAsync, user,
                dataverse.Value.EnvironmentUrl, logger, cancellationToken, time: time),
            result => result.IsError == true ? 0 : 1);

    /// <param name="save">The staged-file save (<see cref="StagedDocumentPersistService.SaveAsync"/> in production).</param>
    internal static async Task<CallToolResult> RunAsync(
        IDictionary<string, JsonElement>? arguments,
        HttpContext? http,
        ITenantCache cache,
        RecordCreationService recordCreation,
        RecordDraftStore drafts,
        Func<StagedDocumentSaveRequest, HttpContext, CancellationToken, Task<StagedDocumentSaveResult>> save,
        IDataverseUserClient user,
        string? environmentUrl,
        ILogger logger,
        CancellationToken cancellationToken,
        TimeSpan? commitDeadline = null,
        TimeProvider? time = null)
    {
        // ADR-028 A10: no caller, nothing read. The draft and the keys are the caller's tid + oid.
        if (!PlanAndLookupToolSupport.HasCaller(http) || CreateRecordTool.OwnerOf(http!) is not { } owner)
        {
            return DocumentToolSupport.Failure(DocumentToolSupport.UserContextRequired, http);
        }

        var caller = http!;
        if (!TryReadArguments(arguments, caller, out var input, out var argumentError))
        {
            return argumentError!;
        }

        // A malformed id names no draft: the same not-found as another caller's (GetRecordDraftTool's rule).
        if (input.DraftId is not { } draftGuid)
        {
            return DocumentToolSupport.Failure(DraftNotFound, caller);
        }

        var draftId = draftGuid.ToString("N");
        var wireId = draftGuid.ToString("D");
        return input.Discard
            ? await DiscardAsync(owner, draftId, wireId, caller, cache, drafts, user, environmentUrl, logger, cancellationToken)
            : await CommitOnceAsync(input, owner, draftId, wireId, caller, cache, recordCreation, drafts, save, user, environmentUrl, logger, cancellationToken, commitDeadline ?? CommitDeadline, time ?? TimeProvider.System);
    }

    // ---- commit ---------------------------------------------------------------------------------------------------------------

    private static async Task<CallToolResult> CommitOnceAsync(
        CommitInput input, RecordDraftOwner owner, string draftId, string wireId, HttpContext http, ITenantCache cache,
        RecordCreationService recordCreation, RecordDraftStore drafts,
        Func<StagedDocumentSaveRequest, HttpContext, CancellationToken, Task<StagedDocumentSaveResult>> save,
        IDataverseUserClient user, string? environmentUrl, ILogger logger, CancellationToken cancellationToken, TimeSpan commitDeadline, TimeProvider time)
    {
        // Keyed by the draft (one create per draft). The key's fingerprint is the draft's (shared with discard); the payload a retry must
        // repeat is kept inside the entry.
        var fingerprint = DraftFingerprint(wireId);
        var payloadFingerprint = McpIdempotency.FingerprintOf(input.Payload!.Value.GetRawText());
        // The replay callback is synchronous: it notes the entry, and the record's number and title are read again below.
        RetryEntry? replayed = null;
        var result = await McpIdempotency.RunOnceAsync<RetryEntry>(
            CommitScope, cache, http, wireId, fingerprint,
            replay: earlier =>
            {
                // Discarded (or a discard cut off): the draft is gone, as for any commit after a Cancel.
                if (earlier.Discarded)
                {
                    return DocumentToolSupport.Failure(DraftNotFound, http);
                }

                // A pending entry whose writer is gone, or a create that threw: it may have been created, so never create again.
                if (earlier.IsPending || earlier.OutcomeUnknown || earlier.RecordId is null || RecordFieldSets.Get(earlier.RecordType) is null)
                {
                    return DocumentToolSupport.Failure(OutcomeUnknownError(earlier.RecordType), http);
                }

                if (!string.Equals(earlier.PayloadFingerprint, payloadFingerprint, StringComparison.Ordinal))
                {
                    return DocumentToolSupport.Failure(McpIdempotency.KeyReused, http); // reworded by InCommitWords
                }

                replayed = earlier;
                return DocumentToolSupport.Failure(DraftUnavailable, http); // not returned: replaced below by the record read again
            },
            run: () => CommitDraftAsync(
                input.Payload!.Value, owner, draftId, fingerprint, payloadFingerprint, http, recordCreation, drafts, save, user, environmentUrl, logger,
                cancellationToken, commitDeadline, time),
            logger, cancellationToken, failClosed: true, lockDuration: CommitLockDuration,
            pendingEntry: () => RetryEntry.PendingOf(fingerprint));

        if (replayed is { RecordId: { } id } entry)
        {
            var set = RecordFieldSets.Get(entry.RecordType)!;
            return await ResultOfAsync(set, Guid.Parse(id), entry.Warnings, entry.FileCount, user, environmentUrl, logger, replay: true, cancellationToken);
        }

        return InCommitWords(result, http);
    }

    /// <summary>
    /// The retry key's own answers, in the commit's words: the key is the draft, so "use a new idempotencyKey" could never help. The codes
    /// and statuses are McpIdempotency's.
    /// </summary>
    private static CallToolResult InCommitWords(CallToolResult result, HttpContext http) =>
        DecisionToolCall.OutcomeOf(result) switch
        {
            McpIdempotency.KeyReusedReasonCode => DocumentToolSupport.Failure(McpIdempotency.KeyReused with
            {
                Message = "This draft was already submitted with other values, so nothing new was created. Check the record in Spaarke, or start the create again.",
            }, http),
            McpIdempotency.KeyInProgressReasonCode => DocumentToolSupport.Failure(McpIdempotency.KeyInProgress with
            {
                Message = "This draft is already being created or discarded, so nothing new was started. Wait a moment, then check the record in Spaarke.",
            }, http),
            McpIdempotency.UnavailableReasonCode => DocumentToolSupport.Failure(McpIdempotency.Unavailable with
            {
                Message = "The draft could not be checked just now, so nothing was created. Try again shortly.",
            }, http),
            _ => result,
        };

    /// <summary>The one commit: the caller's draft, the route's create, the file saves, the draft delete. Returns the entry to keep.</summary>
    private static async Task<(CallToolResult Result, RetryEntry? Kept)> CommitDraftAsync(
        JsonElement payload, RecordDraftOwner owner, string draftId, string fingerprint, string payloadFingerprint, HttpContext http,
        RecordCreationService recordCreation, RecordDraftStore drafts,
        Func<StagedDocumentSaveRequest, HttpContext, CancellationToken, Task<StagedDocumentSaveResult>> save,
        IDataverseUserClient user, string? environmentUrl, ILogger logger, CancellationToken cancellationToken, TimeSpan commitDeadline, TimeProvider time)
    {
        // FR-06 d: the caller's own draft, read again under tid + oid + id. Nothing is written for any other answer. Not cancelled with the
        // caller: a run that throws leaves the pending entry (outcome unknown) although nothing was asked of the service.
        var read = await drafts.GetAsync(owner, draftId, CancellationToken.None);
        if (read.Outcome == RecordDraftOutcome.Unavailable)
        {
            return (DocumentToolSupport.Failure(DraftUnavailable, http), null);
        }

        if (read.Value is not { Kind: RecordDraftKind.Create } draft || RecordFieldSets.Get(draft.RecordType) is not { } set)
        {
            return (DocumentToolSupport.Failure(DraftNotFound, http), null);
        }

        // The caller went away before the create started: nothing was asked of the service, so nothing is kept (a returned "did not
        // write" removes the pending entry; a throw here would keep it and lock the draft as outcome unknown).
        if (cancellationToken.IsCancellationRequested)
        {
            return (DocumentToolSupport.Failure(NotStarted, http), null);
        }

        // Not cancelled with the caller: the check above answered a cancel before the create, and from here the decision and the one
        // app-only write run to their end, so a caller that goes away leaves neither a stranded draft (a cancelled decision kept as
        // outcome unknown) nor a record without its files. They are bounded by the commit's own deadline instead (CommitDeadline).
        using var deadlineSource = new CancellationTokenSource(commitDeadline, time); // the host's clock, so a test can pass the deadline without waiting
        var deadline = deadlineSource.Token;

        ChildRecordEndpoints.CallerCreate create;
        try
        {
            // FR-06: the child-records route's own request for this payload, as this caller (no mapping source named, no secure intent).
            create = await ChildRecordEndpoints.CreateAsCallerAsync(set.Table, payload, user, recordCreation, http, logger, deadline);
        }
        catch (Exception ex)
        {
            // The service threw after its decision: the one write may have happened. Kept under the key, so a retry never creates again.
            logger.LogError(
                "MCP tool {ToolName}: the {RecordType} create faulted ({ExceptionType}, deadline passed: {DeadlinePassed}); outcome unknown. CorrelationId={CorrelationId}",
                ToolName, set.RecordType, ex.GetType().Name, deadline.IsCancellationRequested, http.TraceIdentifier);
            return (DocumentToolSupport.Failure(OutcomeUnknownError(set.RecordType), http), RetryEntry.UnknownOf(fingerprint, set.RecordType));
        }

        if (create.Problem is not null || create.Outcome is not { } outcome)
        {
            // The route's own problem before the service ran (no caller-access probe): nothing was created.
            return (DocumentToolSupport.Failure(RecordToolSupport.CreateRefusalError(NoDecision(set), set, http.TraceIdentifier, atCommit: true), http), null);
        }

        if (outcome.Refusal is { } refusal)
        {
            logger.LogWarning(
                "MCP tool {ToolName}: the {RecordType} create was refused ({Kind} {Code}); the draft is kept. CorrelationId={CorrelationId}",
                ToolName, set.RecordType, refusal.Kind, refusal.Code, http.TraceIdentifier);
            return (DocumentToolSupport.Failure(RecordToolSupport.CreateRefusalError(refusal, set, http.TraceIdentifier, atCommit: true), http), null);
        }

        if (outcome.CreatedId is not { } recordId)
        {
            // Neither a row nor a refusal: never a success (the route's 500 no-decision).
            return (DocumentToolSupport.Failure(RecordToolSupport.CreateRefusalError(NoDecision(set), set, http.TraceIdentifier, atCommit: true), http), null);
        }

        // From here the record exists: the files follow it and the draft goes, whatever the caller does now.
        var warnings = new List<string>(outcome.Warnings);
        var saved = await SaveFilesAsync(draft, set, recordId, owner, http, drafts, save, warnings, logger, deadline);

        var deleted = await drafts.DeleteAsync(owner, draftId, CancellationToken.None);
        if (!deleted.IsOk)
        {
            logger.LogWarning(
                "MCP tool {ToolName}: the committed draft was not deleted ({Outcome}); it lapses in 4 hours. CorrelationId={CorrelationId}",
                ToolName, deleted.Outcome, http.TraceIdentifier);
        }

        logger.LogInformation(
            "MCP tool {ToolName}: created a {RecordType}; {FileCount} files, {SavedCount} saved, {Bytes} bytes; {WarningCount} warnings. CorrelationId={CorrelationId}",
            ToolName, set.RecordType, draft.Files.Count, saved, draft.Files.Sum(f => f.SizeBytes), warnings.Count, http.TraceIdentifier);

        var result = await ResultOfAsync(set, recordId, warnings, draft.Files.Count, user, environmentUrl, logger, replay: false, CancellationToken.None);
        return (result, new RetryEntry(
            fingerprint, set.RecordType, recordId.ToString("D"), warnings, draft.Files.Count, OutcomeUnknown: false, IsPending: false,
            PayloadFingerprint: payloadFingerprint));
    }

    /// <summary>
    /// Saves each staged file to the new record, one after the other (FR-06 b, f). A file that cannot be read from the draft or is not saved
    /// adds a warning naming its position and the save's code, never its name; a saved file with a warning (index or profile not queued)
    /// adds that warning. Returns how many were saved.
    /// </summary>
    private static async Task<int> SaveFilesAsync(
        RecordDraft draft, RecordFieldSet set, Guid recordId, RecordDraftOwner owner, HttpContext http, RecordDraftStore drafts,
        Func<StagedDocumentSaveRequest, HttpContext, CancellationToken, Task<StagedDocumentSaveResult>> save, List<string> warnings, ILogger logger,
        CancellationToken deadline)
    {
        var saved = 0;
        for (var i = 0; i < draft.Files.Count; i++)
        {
            var position = $"File {i + 1} of {draft.Files.Count}";
            if (deadline.IsCancellationRequested)
            {
                // The commit's deadline passed before this file's save started: the record stands, so each such file is a warning (as any
                // file not saved). A save that has started is not cut off by the deadline (below).
                warnings.Add($"{position} was not saved because creating the {set.RecordType} took too long. Add it from the {set.RecordType} record.");
                continue;
            }

            var content = await drafts.GetFileAsync(owner, draft.DraftId, draft.Files[i].FileId, CancellationToken.None);
            if (!content.IsOk || content.Value is not { } file)
            {
                logger.LogWarning(
                    "MCP tool {ToolName}: staged file {Index} could not be read ({Outcome}). CorrelationId={CorrelationId}",
                    ToolName, i + 1, content.Outcome, http.TraceIdentifier);
                warnings.Add($"{position} could not be read from the draft, so it was not saved. Add it from the {set.RecordType} record.");
                continue;
            }

            StagedDocumentSaveResult outcome;
            try
            {
                // Run to a defined outcome, not on the deadline: cancelling the upload PUT after Graph committed the item (before the reply)
                // would leave an SPE file with no document row and a later manual add would hit 409 file_name_taken. Each call is bounded by
                // its client's timeout.
                outcome = await save(
                    new StagedDocumentSaveRequest(owner.TenantId, owner.Oid, set.Table, recordId, file.File.Name, file.Content, http.TraceIdentifier),
                    http, CancellationToken.None);
            }
            catch (Exception ex)
            {
                logger.LogError(
                    "MCP tool {ToolName}: staged file {Index} save faulted ({ExceptionType}). CorrelationId={CorrelationId}",
                    ToolName, i + 1, ex.GetType().Name, http.TraceIdentifier);
                outcome = new StagedDocumentSaveResult(null, StagedDocumentSaveCodes.UploadFailed);
            }

            if (outcome.Saved)
            {
                saved++;
                if (outcome.WarningCode is { } queued)
                {
                    warnings.Add($"{position} was saved, but it was not queued for search or its profile ({queued}).");
                }

                continue;
            }

            warnings.Add($"{position} was not saved ({outcome.WarningCode ?? StagedDocumentSaveCodes.UploadFailed}). Add it from the {set.RecordType} record.");
        }

        return saved;
    }

    /// <summary>
    /// The widget's result: the id, the number and title read as the caller (null when the read fails; the record still stands), the
    /// Console link and the warnings. The text names the record type, the number and counts only.
    /// </summary>
    private static async Task<CallToolResult> ResultOfAsync(
        RecordFieldSet set, Guid recordId, IReadOnlyList<string> warnings, int fileCount, IDataverseUserClient user, string? environmentUrl,
        ILogger logger, bool replay, CancellationToken cancellationToken)
    {
        string? number = null;
        string? title = null;
        var card = await RecordToolSupport.ReadCardAsync(user, set, recordId, ResultKeys, logger, cancellationToken);
        if (card.Outcome == RecordToolSupport.CardReadOutcome.Read)
        {
            number = card.Fields.FirstOrDefault(f => f.Key == "number")?.Value;
            title = card.Fields.FirstOrDefault(f => f.Key == "title")?.Value;
        }

        return ResultOf(set, recordId, number, title, RecordToolSupport.OpenLink(environmentUrl, set, recordId), warnings, fileCount, replay);
    }

    /// <summary>The result, pure: the text names the record type, its number and counts; the values are in <c>structuredContent</c> only.</summary>
    internal static CallToolResult ResultOf(
        RecordFieldSet set, Guid recordId, string? number, string? title, string? consoleLink, IReadOnlyList<string> warnings, int fileCount, bool replay)
    {
        var text = $"Created {set.RecordType}{(string.IsNullOrWhiteSpace(number) ? string.Empty : " " + number)}."
                   + (warnings.Count == 0 ? string.Empty : $" {warnings.Count} warning{(warnings.Count == 1 ? string.Empty : "s")}.")
                   + (fileCount == 0 ? string.Empty : $" {fileCount} staged file{(fileCount == 1 ? string.Empty : "s")}.")
                   + (replay ? " It was already created from this draft; nothing new was created." : string.Empty);
        return DecisionToolCall.Success(text, new CommitBody(recordId.ToString("D"), number, title, consoleLink, warnings));
    }

    private static RecordCreationRefusal NoDecision(RecordFieldSet set) =>
        new(RecordCreationRefusalKind.Unavailable, ChildRecordEndpoints.NoDecisionCode, $"The {set.RecordType} was not created.");

    internal static McpToolError OutcomeUnknownError(string recordType)
    {
        // A pending entry does not know its record type.
        recordType = string.IsNullOrWhiteSpace(recordType) ? "record" : recordType;
        return new(
            OutcomeUnknownReasonCode,
            $"Spaarke could not confirm whether the {recordType} was created, and this draft cannot be created again. Check whether the {recordType} was created in Spaarke; to create it, start the create again.",
            StatusCodes.Status500InternalServerError);
    }

    // ---- discard (FR-15 b) ----------------------------------------------------------------------------------------------------

    /// <summary>
    /// Discard through the COMMIT's key (the draft id, per caller; <see cref="CommitScope"/>), so it can never overlap a commit: while the
    /// commit holds the key discard is refused and deletes nothing; what the commit left in the entry (a record, an unknown outcome, a
    /// discard) decides the answer (class remarks). A repeated discard replays success.
    /// </summary>
    private static async Task<CallToolResult> DiscardAsync(
        RecordDraftOwner owner, string draftId, string wireId, HttpContext http, ITenantCache cache, RecordDraftStore drafts,
        IDataverseUserClient user, string? environmentUrl, ILogger logger, CancellationToken cancellationToken)
    {
        var fingerprint = DraftFingerprint(wireId);
        // The replay callback is synchronous: it notes the entry; what it means (and the delete it may need) is decided below.
        RetryEntry? earlierEntry = null;
        var result = await McpIdempotency.RunOnceAsync<RetryEntry>(
            CommitScope, cache, http, wireId, fingerprint,
            replay: earlier =>
            {
                earlierEntry = earlier;
                return DocumentToolSupport.Failure(DraftUnavailable, http); // not returned: answered below
            },
            run: async () =>
            {
                var (outcome, deleted) = await DeleteDraftAsync(owner, draftId, wireId, http, drafts, logger);
                return (outcome, deleted ? RetryEntry.DiscardedOf(fingerprint) : null);
            },
            logger, cancellationToken, failClosed: true,
            pendingEntry: () => RetryEntry.PendingDiscardOf(fingerprint));

        if (earlierEntry is { } entry)
        {
            return await DiscardAfterEarlierAsync(entry, owner, draftId, wireId, http, drafts, user, environmentUrl, logger);
        }

        return InDiscardWords(result, http);
    }

    /// <summary>What a discard answers when the key already holds an entry (the commit's, or an earlier discard's).</summary>
    private static async Task<CallToolResult> DiscardAfterEarlierAsync(
        RetryEntry entry, RecordDraftOwner owner, string draftId, string wireId, HttpContext http, RecordDraftStore drafts,
        IDataverseUserClient user, string? environmentUrl, ILogger logger)
    {
        // An earlier discard: success again. A discard cut off before it recorded (its entry still pending, the lock gone): finish it.
        if (entry.Discarded)
        {
            if (!entry.IsPending)
            {
                return DiscardedResult(wireId);
            }

            // The first discard deleted the draft but its entry stayed pending (the record write failed or the process died after the
            // delete): a draft that is already gone is the discard's goal, so not found is success. Any other failure is answered as is.
            var (finished, _) = await DeleteDraftAsync(owner, draftId, wireId, http, drafts, logger);
            return DecisionToolCall.OutcomeOf(finished) == DraftNotFound.ReasonCode ? DiscardedResult(wireId) : finished;
        }

        // The commit created the record: never delete the draft or its files (a delete that failed lapses by itself).
        if (entry is { RecordId: { } id, OutcomeUnknown: false, IsPending: false } && Guid.TryParse(id, out var recordId)
            && RecordFieldSets.Get(entry.RecordType) is { } set)
        {
            string? number = null;
            var card = await RecordToolSupport.ReadCardAsync(user, set, recordId, ResultKeys, logger, CancellationToken.None);
            if (card.Outcome == RecordToolSupport.CardReadOutcome.Read)
            {
                number = card.Fields.FirstOrDefault(f => f.Key == "number")?.Value;
            }

            var named = string.IsNullOrWhiteSpace(number) ? set.RecordType : $"{set.RecordType} {number}";
            return DocumentToolSupport.Failure(
                new McpToolError(
                    AlreadyCreatedReasonCode,
                    $"This draft was already created as the {named}, so nothing was discarded. Open it in Spaarke.",
                    StatusCodes.Status409Conflict,
                    new AlreadyCreatedBody(id, number, RecordToolSupport.OpenLink(environmentUrl, set, recordId))),
                http);
        }

        // A commit whose outcome is unknown (the service threw, or its writer is gone with the entry still pending): the record may exist.
        // The draft can never be committed again, so it is deleted; the answer says the outcome could not be confirmed.
        var (deleteResult, deleted) = await DeleteDraftAsync(owner, draftId, wireId, http, drafts, logger);
        if (!deleted)
        {
            return deleteResult;
        }

        var recordType = string.IsNullOrWhiteSpace(entry.RecordType) ? "record" : entry.RecordType;
        return DocumentToolSupport.Failure(
            new McpToolError(
                OutcomeUnknownReasonCode,
                $"The draft was discarded, but Spaarke could not confirm whether the {recordType} was created. Check whether the {recordType} was created in Spaarke.",
                StatusCodes.Status500InternalServerError),
            http);
    }

    /// <summary>
    /// Reads the caller's draft (an expired one is not found by its own end of life, not only once the cache has dropped it) and deletes it
    /// with its files. <c>Deleted</c> is true when the draft was there and is gone; the result is then the discard's success. Not cancelled
    /// with the caller: once the key's entry is pending, a half-run discard would strand it.
    /// </summary>
    private static async Task<(CallToolResult Result, bool Deleted)> DeleteDraftAsync(
        RecordDraftOwner owner, string draftId, string wireId, HttpContext http, RecordDraftStore drafts, ILogger logger)
    {
        var unavailable = DraftUnavailable with { Message = "The draft could not be discarded just now. Try again shortly." };
        var current = await drafts.GetAsync(owner, draftId, CancellationToken.None);
        if (current.Outcome == RecordDraftOutcome.Unavailable)
        {
            return (DocumentToolSupport.Failure(unavailable, http), false);
        }

        if (current.Value is not { Kind: RecordDraftKind.Create })
        {
            return (DocumentToolSupport.Failure(DraftNotFound, http), false);
        }

        var deleted = await drafts.DeleteAsync(owner, draftId, CancellationToken.None);
        if (deleted.Outcome == RecordDraftOutcome.Unavailable)
        {
            return (DocumentToolSupport.Failure(unavailable, http), false);
        }

        if (!deleted.IsOk)
        {
            return (DocumentToolSupport.Failure(DraftNotFound, http), false);
        }

        logger.LogInformation("MCP tool {ToolName}: discarded a draft. CorrelationId={CorrelationId}", ToolName, http.TraceIdentifier);
        return (DiscardedResult(wireId), true);
    }

    /// <summary>The retry key's own answers, in the discard's words (the key is the draft; the codes and statuses are McpIdempotency's).</summary>
    private static CallToolResult InDiscardWords(CallToolResult result, HttpContext http) =>
        DecisionToolCall.OutcomeOf(result) switch
        {
            McpIdempotency.KeyInProgressReasonCode => DocumentToolSupport.Failure(McpIdempotency.KeyInProgress with
            {
                Message = "This draft is being created or discarded, so nothing was discarded. Wait a moment, then check the record in Spaarke.",
            }, http),
            McpIdempotency.UnavailableReasonCode => DocumentToolSupport.Failure(McpIdempotency.Unavailable with
            {
                Message = "The draft could not be checked just now, so nothing was discarded. Try again shortly.",
            }, http),
            _ => result,
        };

    private static CallToolResult DiscardedResult(string wireId) =>
        DecisionToolCall.Success("The draft was discarded; nothing was created.", new DiscardBody(wireId, Discarded: true));

    /// <summary>
    /// The one fingerprint every call on a draft carries (commit and discard alike): the draft's. The entry's kind, not a fingerprint
    /// mismatch, decides what each call answers; a commit's payload fingerprint is kept inside its entry.
    /// </summary>
    internal static string DraftFingerprint(string wireId) => McpIdempotency.FingerprintOf("record-draft", wireId);

    // ---- arguments --------------------------------------------------------------------------------------------------------------

    /// <param name="DraftId">The draft id, or null when it is not a GUID (not found).</param>
    /// <param name="Discard">action = discard.</param>
    /// <param name="Payload">commit: the Web API payload object.</param>
    /// <param name="IdempotencyKey">commit: the widget's retry key, if sent (not needed: a draft is created once).</param>
    internal sealed record CommitInput(Guid? DraftId, bool Discard, JsonElement? Payload, string? IdempotencyKey);

    /// <summary>
    /// The closed argument set: <c>draftId</c> (text); <c>action</c> <c>commit</c> (default) or <c>discard</c>; for commit, <c>payload</c>
    /// (an object) is required and <c>idempotencyKey</c> (text) optional; discard takes no <c>payload</c>. Messages name arguments, never a value.
    /// </summary>
    internal static bool TryReadArguments(IDictionary<string, JsonElement>? arguments, HttpContext? http, out CommitInput input, out CallToolResult? error)
    {
        input = null!;
        error = null;
        var fix = $"{ToolName} takes {DraftIdArgument} (text) and {ActionArgument} ({CommitAction} or {DiscardAction}; {CommitAction} by default); "
                  + $"{CommitAction} also takes {PayloadArgument} (the record's Web API payload object) and optionally {IdempotencyKeyArgument} (text).";
        if (arguments is null || arguments.Keys.Any(k => !Arguments.Contains(k, StringComparer.Ordinal))
            || !arguments.TryGetValue(DraftIdArgument, out var idElement) || idElement.ValueKind != JsonValueKind.String)
        {
            error = DocumentToolSupport.InvalidArgument(fix, http);
            return false;
        }

        var action = CommitAction;
        if (arguments.TryGetValue(ActionArgument, out var actionElement) && actionElement.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
        {
            action = actionElement.ValueKind == JsonValueKind.String ? actionElement.GetString()!.Trim() : string.Empty;
            if (action is not (CommitAction or DiscardAction))
            {
                error = DocumentToolSupport.InvalidArgument(fix, http);
                return false;
            }
        }

        var draftId = Guid.TryParse(idElement.GetString()!.Trim(), out var id) && id != Guid.Empty ? id : (Guid?)null;
        var hasPayload = arguments.TryGetValue(PayloadArgument, out var payload) && payload.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined);
        if (action == DiscardAction)
        {
            if (hasPayload)
            {
                error = DocumentToolSupport.InvalidArgument($"{DiscardAction} takes no {PayloadArgument}. {fix}", http);
                return false;
            }

            input = new CommitInput(draftId, Discard: true, null, null);
            return true;
        }

        string? key = null;
        if (arguments.TryGetValue(IdempotencyKeyArgument, out var keyElement) && keyElement.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
        {
            if (keyElement.ValueKind != JsonValueKind.String)
            {
                error = DocumentToolSupport.InvalidArgument(fix, http);
                return false;
            }

            key = keyElement.GetString()!.Trim();
        }

        if (!hasPayload || payload.ValueKind != JsonValueKind.Object)
        {
            error = DocumentToolSupport.InvalidArgument(fix, http);
            return false;
        }

        if (key is { Length: > CreateRecordTool.IdempotencyKeyMaxLength })
        {
            error = DocumentToolSupport.InvalidArgument($"'{IdempotencyKeyArgument}' must be at most {CreateRecordTool.IdempotencyKeyMaxLength} characters.", http);
            return false;
        }

        input = new CommitInput(draftId, Discard: false, payload.Clone(), key);
        return true;
    }

    // ---- what the keys keep -----------------------------------------------------------------------------------------------------

    /// <summary><c>structuredContent</c> of a commit: the record, for the widget's success view (ADR-044 bare lowercase GUID).</summary>
    internal sealed record CommitBody(string Id, string? Number, string? Title, string? ConsoleLink, IReadOnlyList<string> Warnings);

    /// <summary><c>structuredContent</c> of a discard.</summary>
    internal sealed record DiscardBody(string DraftId, bool Discarded);

    /// <summary>The widget's answer to a discard of a draft whose record exists (the error's <c>partial</c>).</summary>
    internal sealed record AlreadyCreatedBody(string Id, string? Number, string? ConsoleLink);

    /// <summary>
    /// What a draft's key keeps, for commit and discard alike: the fingerprint (the draft's), the record type, the created id, the warnings
    /// (fixed words and codes: no field value, no file name), the file count and the commit's payload fingerprint; or, pending or with an
    /// unknown outcome, no id; or <see cref="Discarded"/> (pending while a discard runs). The number and title are read again on a replay.
    /// </summary>
    internal sealed record RetryEntry(
        string Fingerprint, string RecordType, string? RecordId, IReadOnlyList<string> Warnings, int FileCount, bool OutcomeUnknown, bool IsPending,
        bool Discarded = false, string? PayloadFingerprint = null)
        : IMcpRetryEntry
    {
        internal static RetryEntry PendingOf(string fingerprint) => new(fingerprint, string.Empty, null, [], 0, OutcomeUnknown: false, IsPending: true);

        internal static RetryEntry PendingDiscardOf(string fingerprint) =>
            new(fingerprint, string.Empty, null, [], 0, OutcomeUnknown: false, IsPending: true, Discarded: true);

        internal static RetryEntry DiscardedOf(string fingerprint) =>
            new(fingerprint, string.Empty, null, [], 0, OutcomeUnknown: false, IsPending: false, Discarded: true);

        internal static RetryEntry UnknownOf(string fingerprint, string recordType) => new(fingerprint, recordType, null, [], 0, OutcomeUnknown: true, IsPending: false);
    }
}
