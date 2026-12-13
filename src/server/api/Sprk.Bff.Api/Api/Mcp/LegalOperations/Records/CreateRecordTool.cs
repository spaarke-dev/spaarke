using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Decisions;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Documents;
using Sprk.Bff.Api.Infrastructure.Auth;
using Sprk.Bff.Api.Infrastructure.Authentication;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Records;
using Sprk.Bff.Api.Services.Records.Jobs;

namespace Sprk.Bff.Api.Api.Mcp.LegalOperations.Records;

// =====================================================================================================================
// spaarkeai-mcp-bff-api-r3 task 024 (spec FR-01, FR-02, FR-03 queue, NFR-01, NFR-02, NFR-04, NFR-05, NFR-06, NFR-08; ADR-009, ADR-015,
// ADR-028 A10, ADR-044).
//
// PLACEMENT JUSTIFICATION (CLAUDE.md section 10; .claude/constraints/bff-extensions.md; spec "Placement & New Components"). A thin MCP
// adapter inside the BFF on the existing /mcp/legal-operations host over services that already exist: the create decision
// (RecordCreationService.DecideOnlyAsync), the draft store (task 011), the pre-fill queue (task 023) and the retry key (McpIdempotency). No
// package, no DI registration (found by [McpArea]), no background work of its own (the job is the existing sdap-jobs queue), no AI-internal
// type. It writes nothing to Dataverse or SPE (NFR-04): only the draft store's cache entries.
//
// COMPONENT JUSTIFICATION (CLAUDE.md section 11).
//   Existing: spaarke_create_task (a model-callable write with a retry key, McpIdempotency), RecordCreationService.DecideOnlyAsync (the
//     create's own decision with no write, CAPABILITY-INDEX row 4), RecordDraftStore, RecordPrefillQueue, ComposeEmailTool (a model-visible
//     tool that opens a widget).
//   Extension: no tool stages a record create: spaarke_create_task writes at once and has no files or widget. This tool adds only the
//     argument and file checks, the refusal mapping and the slim result; it copies no privilege check and adds no store.
//   Cost of doing nothing: Copilot cannot start a matter or project create or carry the user's files and words to the Create wizard
//     widget (owner requirement 1, success criteria 1-2).
// =====================================================================================================================

/// <summary>
/// <c>spaarke_create_record</c> (FR-01): stages a matter or project create as a draft (the user's plain-word hints and up to five files)
/// and opens the Spaarke Create window, where the user reviews it and presses Create. Model-visible, a reversible write (NFR-06): not
/// destructive, idempotent, with a required <c>idempotencyKey</c>. It writes nothing to Dataverse or SPE.
/// </summary>
/// <remarks>
/// <para><b>As the caller (ADR-028 A10, FR-01 b, c).</b> No signed-in caller (or no <c>tid</c>/<c>oid</c>) is <c>UserContextRequired</c> and
/// nothing is stored. Whether the caller may create the record type is <see cref="RecordCreationService.DecideOnlyAsync"/>, called with the
/// request the child-records route builds for the table (<c>POST /api/v1/child-records/{table}</c>, <c>ChildRecordEndpoints.CreateAsync</c>:
/// the Web API payload, the inferred field-mapping source, no secure intent, the caller principal). The payload's only column is the
/// primary name of the field set's "title" field (<c>sprk_mattername</c> / <c>sprk_projectname</c>) set to <c>null</c> (owner decision
/// 2026-12-13, notes/decisions.md "Task 024 — create decision at staging"): the service refuses a payload with no column, and the hints
/// are plain words, not bound columns, so no user text and no invented value enters the decision; it is the table's own (WhoAmI, Create
/// privilege, the owner). Commit (task 026) decides the real row again. A refusal is the route's <c>reasonCode</c> (<see cref="RecordToolSupport.CreateRefusalError"/>) and nothing is staged. No
/// authorization decision is kept in the draft (ADR-009).</para>
/// <para><b>Files (FR-02).</b> <see cref="RecordToolSupport.CheckFiles"/>: at most five, 10 MB each and 30 MB in all decoded, the pre-fill
/// allow-list, valid base64; any refusal stages nothing.</para>
/// <para><b>Retry key (FR-01 d).</b> <see cref="McpIdempotency"/> (fail open, as <c>spaarke_create_task</c>): the same key and inputs from the
/// same caller answer the first draft's id and stage and queue nothing; the same key with other inputs is <c>mcp.idempotency_key_reused</c>.
/// The draft store's own retry key is NOT used here (one mechanism per purpose): only McpIdempotency fingerprints the inputs. A key whose
/// draft has expired answers <c>record.draft_not_found</c> and asks for a new key.</para>
/// <para><b>Pre-fill (FR-03).</b> With files, <see cref="RecordPrefillQueue.QueueAsync"/> runs after the draft is stored and the tool does
/// not wait for the job. A queue that refused leaves the draft at stage failed (<c>queue_unavailable</c>) and the draft is still returned:
/// the form stays usable. The draft store failing is <see cref="RecordDraftStore.UnavailableReasonCode"/> and nothing is queued.</para>
/// <para><b>Model-visible text (ADR-015, FR-01 f).</b> "Draft matter ready for review; N files attached" and <c>structuredContent</c>
/// <c>{ draftId }</c> (a bare lowercase GUID, ADR-044): no hint value, no file name, no file content. Logs carry the tool name, outcome,
/// latency, counts and correlation id (the store adds opaque ids and byte sizes).</para>
/// </remarks>
[McpArea(McpEndpoints.LegalOperationsArea)]
[Authorize]
internal sealed class CreateRecordTool : McpToolDefinition
{
    internal const string ToolName = "spaarke_create_record";

    internal const string FieldsArgument = "fields";
    internal const string FilesArgument = "files";
    internal const string IdempotencyKeyArgument = McpToolAuthorization.IdempotencyKeyArgument;

    internal const string FileNameProperty = "name";
    internal const string FileContentTypeProperty = "contentType";
    internal const string FileContentProperty = "content";

    /// <summary>The longest retry key accepted, in characters (as <c>spaarke_create_task</c>).</summary>
    internal const int IdempotencyKeyMaxLength = Tasks.CreateTaskTool.IdempotencyKeyMaxLength;

    /// <summary>The longest hint accepted, in characters.</summary>
    internal const int HintMaxLength = 2_000;

    /// <summary>
    /// The most the hints of one draft may take together as JSON string content (escaped, UTF-8). The widget's read
    /// (<c>spaarke_get_record_draft</c>) returns the hints whole beside the file names and the pre-fill values, and its result must stay
    /// under 64 KiB (NFR-02): five 2,000-character hints of characters JSON escapes would alone be about 60 KB.
    /// </summary>
    internal const int HintsMaxJsonBytes = 24 * 1024;

    /// <summary>
    /// The widget this tool opens. Task 029 owns <c>RecordCreateWidgetResource</c> and replaces this string with its <c>Uri</c>.
    /// </summary>
    private const string RecordCreateWidgetUri = "ui://spaarke/record-create.html";

    internal const string RetryResource = "mcp-create-record";

    internal const string LockResource = "mcp-create-record-lock";

    private static readonly McpIdempotencyScope Scope = new(ToolName, RetryResource, LockResource);

    private static readonly string[] Arguments = [RecordToolSupport.RecordTypeArgument, FieldsArgument, FilesArgument, IdempotencyKeyArgument];

    private static readonly string[] FileProperties = [FileNameProperty, FileContentTypeProperty, FileContentProperty];

    /// <summary>The field-set key whose column is the decision payload's one column (the table's primary name).</summary>
    internal const string DecisionColumnFieldKey = "title";

    /// <summary>The draft store could not be read or written (the cache faulted): nothing staged, nothing queued.</summary>
    internal static McpToolError DraftUnavailable { get; } = new(
        RecordDraftStore.UnavailableReasonCode,
        "The draft could not be saved just now, so nothing was staged. Try again shortly with the same idempotencyKey.",
        StatusCodes.Status503ServiceUnavailable);

    /// <summary>A retry whose first draft has expired (drafts last 4 hours).</summary>
    internal static McpToolError DraftExpired { get; } = new(
        RecordDraftStore.NotFoundReasonCode,
        "The draft staged with this idempotencyKey has expired (drafts last 4 hours). To stage it again, call this tool with a new idempotencyKey.",
        StatusCodes.Status404NotFound);

    /// <summary>A retry whose first draft was removed inside its 4 hours (committed, discarded or lost).</summary>
    internal static McpToolError DraftNoLongerOpen { get; } = new(
        RecordDraftStore.NotFoundReasonCode,
        "The draft staged with this idempotencyKey is no longer open (it was created, discarded or has expired). To stage it again, call this tool with a new idempotencyKey.",
        StatusCodes.Status404NotFound);

    /// <summary>The description the model reads (at most 1,024 characters, "use for / not for").</summary>
    internal const string Description =
        "Use for: starting a new Spaarke matter or project when the user asks to open a new one (\"create a matter for "
        + "the Acme dispute\", \"start a project from this engagement letter\"). It stages a draft and opens the Spaarke Create window "
        + "with the user's words and up to 5 attached files (PDF, DOCX, XLSX or EML; 10 MB each, 30 MB in all, base64); Spaarke reads "
        + "the files and fills the form, and the user checks it and presses Create. Nothing is created until they do. recordType is "
        + "matter or project; fields holds plain words for title, description, type, practiceArea and assignedTo; idempotencyKey is a "
        + "value you make up once per draft and send again unchanged on a retry. Not for: tasks or to-dos (use spaarke_create_task); "
        + "emails; showing or opening an existing matter or project (use spaarke_show_record); finding records (use spaarke_find_records); "
        + "changing an existing matter or project; Microsoft 365 items such as documents, meetings or Planner tasks.";

    private static readonly JsonElement InputSchema = JsonSerializer.SerializeToElement(new JsonObject
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            [RecordToolSupport.RecordTypeArgument] = new JsonObject
            {
                ["type"] = "string",
                ["enum"] = new JsonArray(JsonValue.Create(RecordFieldSets.Matter), JsonValue.Create(RecordFieldSets.Project)),
                ["description"] = "The kind of record to create: matter or project.",
            },
            [FieldsArgument] = new JsonObject
            {
                ["type"] = "object",
                ["description"] = "Optional: what the user said about the record, in plain words. Each is a hint the user can change.",
                ["properties"] = HintProperties(),
                ["additionalProperties"] = false,
            },
            [FilesArgument] = new JsonObject
            {
                ["type"] = "array",
                ["maxItems"] = RecordDraftStore.MaxFiles,
                ["description"] = "Optional: up to 5 files the user attached (PDF, DOCX, XLSX or EML; 10 MB each, 30 MB in all).",
                ["items"] = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        [FileNameProperty] = new JsonObject
                        {
                            ["type"] = "string",
                            ["maxLength"] = RecordToolSupport.MaxFileNameChars,
                            ["description"] = "The file's name with its extension, for example engagement-letter.pdf.",
                        },
                        [FileContentTypeProperty] = new JsonObject { ["type"] = "string", ["description"] = "Optional: the file's MIME type; leave out if unsure." },
                        [FileContentProperty] = new JsonObject
                        {
                            ["type"] = "string",
                            ["contentEncoding"] = "base64",
                            ["description"] = "The file's bytes, base64-encoded.",
                        },
                    },
                    ["required"] = new JsonArray(FileNameProperty, FileContentProperty),
                    ["additionalProperties"] = false,
                },
            },
            [IdempotencyKeyArgument] = new JsonObject
            {
                ["type"] = "string",
                ["maxLength"] = IdempotencyKeyMaxLength,
                ["description"] = "A value you make up once for this draft (for example a GUID) and send again unchanged on a retry.",
            },
        },
        ["required"] = new JsonArray(RecordToolSupport.RecordTypeArgument, IdempotencyKeyArgument),
        ["additionalProperties"] = false,
    });

    /// <summary>The hint keys: the editable fields of the field sets (the same keys on a matter and a project).</summary>
    private static JsonObject HintProperties()
    {
        var properties = new JsonObject();
        foreach (var field in RecordFieldSets.All.SelectMany(s => s.EditableFields).DistinctBy(f => f.Key))
        {
            properties[field.Key] = new JsonObject
            {
                ["type"] = "string",
                ["maxLength"] = HintMaxLength,
                ["description"] = $"{field.Label}, in the user's words.",
            };
        }

        return properties;
    }

    public override McpServerTool Create(IServiceProvider services)
    {
        var tool = McpServerTool.Create(
            CreateAsync,
            new McpServerToolCreateOptions
            {
                Services = services,
                Name = ToolName,
                Title = "Start a matter or project",
                Description = Description,
                ReadOnly = false,
                Destructive = false,
                Idempotent = true,
                OpenWorld = false,
                // MCP Apps: the record create widget renders the draft; the model sees the tool.
                Meta = new JsonObject
                {
                    ["ui"] = new JsonObject { ["resourceUri"] = RecordCreateWidgetUri, ["visibility"] = new JsonArray("model", "app") },
                },
            });

        // The input schema is stated, not inferred; the handler reads the raw arguments against the same closed set.
        tool.ProtocolTool.InputSchema = InputSchema;
        return tool;
    }

    /// <summary>The handler the SDK binds: <see cref="RunAsync"/> inside the one per-call telemetry line (NFR-05; rows = 1 when a draft was answered, 0 for an error).</summary>
    internal static Task<CallToolResult> CreateAsync(
        RequestContext<CallToolRequestParams> request,
        IHttpContextAccessor accessor,
        ITenantCache cache,
        RecordCreationService recordCreation,
        RecordDraftStore drafts,
        RecordPrefillQueue prefill,
        IDataverseUserClient user,
        CallerRecordAccessProbe probe,
        TimeProvider time,
        ILogger<CreateRecordTool> logger,
        CancellationToken cancellationToken) =>
        DecisionToolCall.LogAroundAsync(
            logger, time, ToolName, accessor.HttpContext,
            () => RunAsync(
                request.Params?.Arguments, accessor.HttpContext, cache, recordCreation, drafts, prefill, user, probe, time, logger, cancellationToken),
            result => result.IsError == true ? 0 : 1);

    internal static async Task<CallToolResult> RunAsync(
        IDictionary<string, JsonElement>? arguments,
        HttpContext? http,
        ITenantCache cache,
        RecordCreationService recordCreation,
        RecordDraftStore drafts,
        RecordPrefillQueue prefill,
        IDataverseUserClient user,
        CallerRecordAccessProbe probe,
        TimeProvider time,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        // ADR-028 A10: no caller, no draft. The draft and the retry key are keyed by the caller's tid and oid, so both must be there.
        if (!PlanAndLookupToolSupport.HasCaller(http) || OwnerOf(http!) is not { } owner)
        {
            return DocumentToolSupport.Failure(DocumentToolSupport.UserContextRequired, http);
        }

        if (!TryReadArguments(arguments, http, out var input, out var argumentError))
        {
            return argumentError!;
        }

        if (RecordToolSupport.CheckFiles(input.Files, out var files) is { } fileError)
        {
            return DocumentToolSupport.Failure(fileError, http);
        }

        var caller = http!;
        var fingerprint = FingerprintOf(input, files);
        // A replay inside the 24 h retry window is only trusted after the draft is read again (below): the retry entry outlives the draft,
        // which commit or discard (task 026) deletes. The callback is synchronous, so it only notes the entry it answered from.
        RetryEntry? replayedFrom = null;
        var result = await McpIdempotency.RunOnceAsync<RetryEntry>(
            Scope, cache, caller, input.IdempotencyKey, fingerprint,
            replay: earlier =>
            {
                if (earlier.ExpiresAtUtc <= time.GetUtcNow())
                {
                    return DocumentToolSupport.Failure(DraftExpired, http);
                }

                replayedFrom = earlier;
                return ResultOf(input.Set, earlier.DraftId, earlier.FileCount, earlier.PrefillStarted, replayed: true);
            },
            run: async () =>
            {
                // FR-01 b: the create decision of the child-records route, with no write. A refusal stages nothing and is not remembered.
                var refusal = await DecideAsync(recordCreation, input.Set, caller, user, probe, logger, cancellationToken);
                if (refusal is not null)
                {
                    return (DocumentToolSupport.Failure(RecordToolSupport.CreateRefusalError(refusal, input.Set, caller.TraceIdentifier), caller), null);
                }

                var stored = await drafts.CreateAsync(
                    owner,
                    new RecordDraftNew(RecordDraftKind.Create, input.Set.RecordType, input.Hints, files),
                    cancellationToken);
                if (!stored.IsOk || stored.Value is not { } draft)
                {
                    var error = stored.Outcome == RecordDraftOutcome.LimitExceeded && stored.ReasonCode is { } limit
                        ? new McpToolError(limit, "The files are over the limits: at most 5 files, 10 MB each and 30 MB in all. Send fewer or smaller files.", StatusCodes.Status400BadRequest)
                        : DraftUnavailable;
                    return (DocumentToolSupport.Failure(error, caller), null);
                }

                // The draft exists from here: its retry entry is built now and always returned, so a retry never stages a second draft.
                var draftId = WireIdOf(draft.DraftId);

                // FR-03 d: queue the pre-fill and return without waiting for it. Not cancelled with the caller: the draft is already stored,
                // and a queue that refused leaves it readable at stage failed (the form stays usable). A retry never queues again: a draft
                // left at failed/queue_unavailable is not re-queued (the queue answers AlreadyStarted); reading the files again is a new
                // draft (a new idempotencyKey), and until then the user fills the form in.
                var prefillStarted = true;
                if (draft.Files.Count > 0)
                {
                    var queued = await prefill.QueueAsync(draft.DraftId, owner.TenantId, owner.Oid, caller.TraceIdentifier, CancellationToken.None);
                    prefillStarted = queued != RecordPrefillQueueOutcome.QueueUnavailable;
                }

                return (ResultOf(input.Set, draftId, draft.Files.Count, prefillStarted, replayed: false),
                    new RetryEntry(draftId, fingerprint, draft.ExpiresAtUtc, draft.Files.Count, prefillStarted));
            },
            logger, cancellationToken);

        // FR-01 d: a replay answers "ready for review" only while that draft is still open. Not expired, but deleted (committed or
        // discarded) or lost, is "no longer open": the model is told to stage again under a new key. A store that cannot answer is the
        // store's own unavailable error (the same key may be retried).
        if (replayedFrom is { } entry)
        {
            var current = await drafts.GetAsync(owner, Guid.ParseExact(entry.DraftId, "D").ToString("N"), cancellationToken);
            if (current.Outcome == RecordDraftOutcome.Unavailable)
            {
                return DocumentToolSupport.Failure(DraftUnavailable, http);
            }

            if (current.Value is not { Kind: RecordDraftKind.Create })
            {
                return DocumentToolSupport.Failure(DraftNoLongerOpen, http);
            }
        }

        return result;
    }

    /// <summary>
    /// The create decision of <c>POST /api/v1/child-records/{table}</c> for this record type, asked with nothing written
    /// (<see cref="RecordCreationService.DecideOnlyAsync"/>): the route's request (the Web API payload, the inferred mapping source as the
    /// caller, no secure intent) with <see cref="DecisionPayloadOf"/> as the payload, as the caller. A check that faulted is the service's
    /// own fail-closed refusal; an exception the service did not turn into one is the same refusal here (never a pass).
    /// </summary>
    private static async Task<RecordCreationRefusal?> DecideAsync(
        RecordCreationService recordCreation, RecordFieldSet set, HttpContext http, IDataverseUserClient user, CallerRecordAccessProbe probe,
        ILogger logger, CancellationToken cancellationToken)
    {
        // The route with no mappingSource named: ChildRecordEndpoints.MappingSourceOf(table, null, null) answers (null, null), "infer the
        // source", exactly for the tables in InferMappingSourceTables (matter and project), and no mapping otherwise.
        var mapping = ChildRecordEndpoints.InferMappingSourceTables.Contains(set.Table)
            ? RecordCreationMapping.ForCaller(probe, TokenHelper.ExtractBearerTokenOrNull(http), null, null)
            : null;
        var request = new RecordCreationRequest(set.Table, new RecordCreationPayload.WebApi(DecisionPayloadOf(set)))
        {
            CorrelationId = http.TraceIdentifier,
            Mapping = mapping,
        };

        try
        {
            return await recordCreation.DecideOnlyAsync(
                request, RecordCreationPrincipal.ForCaller(user, CallerResolution.ResolveObjectIdGuid(http.User)), cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogError("MCP tool {ToolName}: the create decision faulted ({ExceptionType}). CorrelationId={CorrelationId}",
                ToolName, ex.GetType().Name, http.TraceIdentifier);
            return new RecordCreationRefusal(RecordCreationRefusalKind.Unavailable, RecordCreationRefusal.CheckFailedCode,
                $"A check before the {set.RecordType} was created could not be completed, so it was not created.");
        }
    }

    /// <summary>
    /// The decision's Web API payload: <c>{ "&lt;primary name&gt;": null }</c>, the column of the field set's "title" field and nothing
    /// else (owner decision 2026-12-13). Never a hint, never an invented value. Pure.
    /// </summary>
    internal static JsonElement DecisionPayloadOf(RecordFieldSet set) =>
        JsonSerializer.SerializeToElement(new JsonObject
        {
            [set.Fields.Single(f => string.Equals(f.Key, DecisionColumnFieldKey, StringComparison.Ordinal)).LogicalName] = null,
        });

    /// <summary>The draft's owner: the verified token's <c>tid</c> and <c>oid</c>, or <c>null</c> when either is missing.</summary>
    internal static RecordDraftOwner? OwnerOf(HttpContext http) =>
        RecordDraftOwner.TryCreate(TenantResolution.ResolveTenantId(http.User), CallerResolution.ResolveObjectId(http.User));

    /// <summary>The store's id (32 hex digits) as the wire's bare lowercase GUID (ADR-044).</summary>
    internal static string WireIdOf(string storeId) => Guid.ParseExact(storeId, "N").ToString("D");

    /// <summary>
    /// The model-visible answer: the slim summary (no hint value, no file name or content, FR-01 f) and <c>{ draftId }</c>. Pure. A replay
    /// gives the same answer with the first draft's id.
    /// </summary>
    internal static CallToolResult ResultOf(RecordFieldSet set, string draftId, int fileCount, bool prefillStarted, bool replayed)
    {
        var text = $"Draft {set.RecordType} ready for review"
                   + (fileCount == 0 ? "." : $"; {fileCount} file{(fileCount == 1 ? string.Empty : "s")} attached.")
                   + " It is open in the Spaarke create window, where the user checks it and presses Create; nothing is created until they do."
                   + (prefillStarted ? string.Empty : " Reading the files could not start, so the form is not filled in from them; the user can fill it in.")
                   + (replayed ? " This draft was already staged with this idempotencyKey; nothing new was staged." : string.Empty);
        return DecisionToolCall.Success(text, new CreateBody(draftId));
    }

    /// <summary><c>structuredContent</c> of <c>spaarke_create_record</c>: the draft the widget opens.</summary>
    internal sealed record CreateBody(string DraftId);

    /// <summary>
    /// What the retry key keeps: the draft's wire id, the fingerprint of the inputs, when the draft lapses, how many files it holds and
    /// whether reading them started (so a replay says the same; no key, no hint, no file name).
    /// </summary>
    internal sealed record RetryEntry(string DraftId, string Fingerprint, DateTimeOffset ExpiresAtUtc, int FileCount, bool PrefillStarted) : IMcpRetryEntry;

    /// <param name="Set">The record type's field set.</param>
    /// <param name="Hints">The hints by field key (only non-blank ones).</param>
    /// <param name="Files">The files as sent (not yet decoded).</param>
    /// <param name="IdempotencyKey">The retry key.</param>
    internal sealed record CreateInput(
        RecordFieldSet Set, IReadOnlyDictionary<string, string> Hints, IReadOnlyList<RecordToolSupport.StagedFileArgument> Files, string IdempotencyKey);

    /// <summary>
    /// The inputs a retry must repeat, as one hash: the record type, the hints in key order and, per file, its name, content type and the
    /// SHA-256 of its bytes (no hint text or file name is kept: only the hash, ADR-015).
    /// </summary>
    internal static string FingerprintOf(CreateInput input, IReadOnlyList<RecordDraftFileInput> files) =>
        McpIdempotency.FingerprintOf(
            input.Set.RecordType,
            JsonSerializer.Serialize(input.Hints.OrderBy(h => h.Key, StringComparer.Ordinal).Select(h => new[] { h.Key, h.Value })),
            JsonSerializer.Serialize(files.Select(f => new[] { f.Name, f.ContentType, Convert.ToHexString(SHA256.HashData(f.Content)) })));

    /// <summary>
    /// The closed argument set: <c>recordType</c> (matter or project) and <c>idempotencyKey</c> required text; <c>fields</c> an optional object
    /// of text hints whose names are field keys, labels or synonyms of the record type's editable fields (a field Copilot may not change is
    /// <see cref="RecordFieldSets.FieldNotEditableReasonCode"/>); <c>files</c> an optional array of <c>{ name, contentType?, content }</c>.
    /// Anything else is refused with the fix, never ignored. The messages name arguments and fields only, never a value.
    /// </summary>
    internal static bool TryReadArguments(
        IDictionary<string, JsonElement>? arguments, HttpContext? http, out CreateInput input, out CallToolResult? error)
    {
        input = null!;
        error = null;
        var fix = $"{ToolName} takes {RecordToolSupport.RecordTypeArgument} (matter or project) and {IdempotencyKeyArgument} (text), and "
                  + $"optionally {FieldsArgument} (an object of text hints: title, description, type, practiceArea, assignedTo) and "
                  + $"{FilesArgument} (an array of {{ {FileNameProperty}, {FileContentTypeProperty}, {FileContentProperty} }} with base64 content). "
                  + "Send the call again with just those.";
        if (arguments is null || arguments.Keys.Any(k => !Arguments.Contains(k, StringComparer.Ordinal)))
        {
            error = DocumentToolSupport.InvalidArgument(fix, http);
            return false;
        }

        if (!TryText(arguments, RecordToolSupport.RecordTypeArgument, out var recordType)
            || !TryText(arguments, IdempotencyKeyArgument, out var key))
        {
            error = DocumentToolSupport.InvalidArgument(fix, http);
            return false;
        }

        if (RecordFieldSets.Get(recordType) is not { } set)
        {
            error = DocumentToolSupport.InvalidArgument($"'{RecordToolSupport.RecordTypeArgument}' must be 'matter' or 'project'.", http);
            return false;
        }

        if (key!.Length > IdempotencyKeyMaxLength)
        {
            error = DocumentToolSupport.InvalidArgument($"'{IdempotencyKeyArgument}' must be at most {IdempotencyKeyMaxLength} characters.", http);
            return false;
        }

        if (!TryReadHints(arguments, set, http, out var hints, out error) || !TryReadFiles(arguments, http, out var files, out error))
        {
            return false;
        }

        input = new CreateInput(set, hints, files, key);
        return true;
    }

    private static bool TryReadHints(
        IDictionary<string, JsonElement> arguments, RecordFieldSet set, HttpContext? http, out IReadOnlyDictionary<string, string> hints, out CallToolResult? error)
    {
        hints = new Dictionary<string, string>();
        error = null;
        if (!IsPresent(arguments, FieldsArgument, out var element))
        {
            return true;
        }

        var editable = string.Join(", ", set.EditableFields.Select(f => f.Key));
        if (element.ValueKind != JsonValueKind.Object)
        {
            error = DocumentToolSupport.InvalidArgument($"'{FieldsArgument}' must be an object of text hints named {editable}.", http);
            return false;
        }

        var read = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            // A field key (title, practiceArea, ...) or a label or synonym of one (FR-14: matched exactly, never fuzzily).
            var field = set.EditableFields.FirstOrDefault(f => string.Equals(f.Key, property.Name, StringComparison.OrdinalIgnoreCase));
            if (field is null)
            {
                var resolution = RecordFieldSets.Resolve(set.RecordType, property.Name);
                if (resolution.Outcome == RecordFieldOutcome.NotEditable)
                {
                    error = DocumentToolSupport.Failure(
                        new McpToolError(
                            RecordFieldSets.FieldNotEditableReasonCode,
                            $"That field cannot be set from Copilot. The fields a {set.RecordType} draft takes are {string.Join(", ", set.EditableLabels)}.",
                            StatusCodes.Status400BadRequest),
                        http);
                    return false;
                }

                field = resolution.Field;
            }

            if (field is null)
            {
                error = DocumentToolSupport.InvalidArgument($"'{FieldsArgument}' takes only {editable}.", http);
                return false;
            }

            if (property.Value.ValueKind is JsonValueKind.Null)
            {
                continue;
            }

            if (property.Value.ValueKind != JsonValueKind.String)
            {
                error = DocumentToolSupport.InvalidArgument($"Each value in '{FieldsArgument}' must be text.", http);
                return false;
            }

            var text = property.Value.GetString()!.Trim();
            if (text.Length > HintMaxLength)
            {
                error = DocumentToolSupport.InvalidArgument($"Each value in '{FieldsArgument}' must be at most {HintMaxLength} characters.", http);
                return false;
            }

            if (text.Length == 0)
            {
                continue;
            }

            if (!read.TryAdd(field.Key, text))
            {
                error = DocumentToolSupport.InvalidArgument($"'{FieldsArgument}' names the {field.Label} field twice; send it once.", http);
                return false;
            }
        }

        if (read.Values.Sum(v => JsonEncodedText.Encode(v).EncodedUtf8Bytes.Length) > HintsMaxJsonBytes)
        {
            error = DocumentToolSupport.InvalidArgument(
                $"The hints in '{FieldsArgument}' are too long together. Send shorter hints (a few words each); the user adds the detail in the Spaarke create window.",
                http);
            return false;
        }

        hints = read;
        return true;
    }

    private static bool TryReadFiles(
        IDictionary<string, JsonElement> arguments, HttpContext? http, out IReadOnlyList<RecordToolSupport.StagedFileArgument> files, out CallToolResult? error)
    {
        files = [];
        error = null;
        if (!IsPresent(arguments, FilesArgument, out var element))
        {
            return true;
        }

        var shape = $"'{FilesArgument}' must be an array of {{ {FileNameProperty} (text), {FileContentTypeProperty} (optional text), {FileContentProperty} (base64 text) }}.";
        if (element.ValueKind != JsonValueKind.Array)
        {
            error = DocumentToolSupport.InvalidArgument(shape, http);
            return false;
        }

        var read = new List<RecordToolSupport.StagedFileArgument>();
        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object
                || item.EnumerateObject().Any(p => !FileProperties.Contains(p.Name, StringComparer.Ordinal))
                || !item.TryGetProperty(FileNameProperty, out var name) || name.ValueKind != JsonValueKind.String
                || string.IsNullOrWhiteSpace(name.GetString())
                || !item.TryGetProperty(FileContentProperty, out var content) || content.ValueKind != JsonValueKind.String
                || (item.TryGetProperty(FileContentTypeProperty, out var type) && type.ValueKind is not (JsonValueKind.String or JsonValueKind.Null)))
            {
                error = DocumentToolSupport.InvalidArgument(shape, http);
                return false;
            }

            var fileName = name.GetString()!.Trim();
            if (fileName.Length > RecordToolSupport.MaxFileNameChars)
            {
                error = DocumentToolSupport.InvalidArgument($"Each file's {FileNameProperty} must be at most {RecordToolSupport.MaxFileNameChars} characters.", http);
                return false;
            }

            var contentType = item.TryGetProperty(FileContentTypeProperty, out var t) && t.ValueKind == JsonValueKind.String ? t.GetString()!.Trim() : string.Empty;
            read.Add(new RecordToolSupport.StagedFileArgument(fileName, contentType, content.GetString()!));
        }

        files = read;
        return true;
    }

    private static bool IsPresent(IDictionary<string, JsonElement> arguments, string name, out JsonElement element) =>
        arguments.TryGetValue(name, out element) && element.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined);

    /// <summary>Required non-blank text, trimmed.</summary>
    private static bool TryText(IDictionary<string, JsonElement> arguments, string name, out string? value)
    {
        value = null;
        if (!IsPresent(arguments, name, out var element) || element.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(element.GetString()))
        {
            return false;
        }

        value = element.GetString()!.Trim();
        return true;
    }
}
