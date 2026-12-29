using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Decisions;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Documents;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Records;
using Sprk.Bff.Api.Services.Records.Jobs;
using Sprk.Bff.Api.Services.Signals;

namespace Sprk.Bff.Api.Api.Mcp.LegalOperations.Records;

// =====================================================================================================================
// spaarkeai-mcp-bff-api-r3 task 042 (spec FR-10, FR-02, FR-03, FR-14, NFR-01, NFR-02, NFR-04, NFR-05, NFR-06, NFR-07, NFR-08; ADR-002,
// ADR-009, ADR-015, ADR-028 A10, ADR-044). ADR tension path A (owner D-003): the update tools wrap RecordUpdateService; there is no
// REST update route.
//
// PLACEMENT JUSTIFICATION (CLAUDE.md section 10; .claude/constraints/bff-extensions.md; spec "Placement & New Components"). A thin MCP
// adapter inside the BFF on the existing /mcp/legal-operations host over components that already exist: the record resolver and the
// caller's card read (RecordToolSupport, task 012), RecordFieldSets (task 010), the record lookup search (task 025), RecordUpdateService's
// pre-confirm checks (task 041), the draft store (task 011), the pre-fill queue (task 023) and the retry key (McpIdempotency). No package,
// no DI registration (found by [McpArea]), no background work of its own, no AI-internal type. It writes nothing to Dataverse or SPE
// (NFR-04): only the draft store's cache entries.
//
// COMPONENT JUSTIFICATION (CLAUDE.md section 11).
//   Existing: DataverseUpdateRecordHandler (the Console chat update), now RecordUpdateService (task 041; CAPABILITY-INDEX row 4, one owner
//     of the update rules); spaarke_create_record (task 024: a model-visible stage-only tool with a retry key, CAPABILITY-INDEX row 49).
//   Extension: no MCP tool changes a matter or project, and the chat handler is an AI IToolHandler, not an MCP tool. This tool adds only
//     the closed argument check, the "drop unchanged / one match or candidates" staging and the slim answer; field eligibility is
//     RecordFieldSets', the update refusals RecordUpdateService's. It copies no rule and no authorization check.
//   Cost of doing nothing: Copilot cannot change a matter's or project's title, description, type, practice area or Assigned To (owner
//     requirement 3; FR-10, success criteria 5-6), and "change the assigned attorney" has no tool that refuses it naming the editable fields.
// =====================================================================================================================

/// <summary>
/// <c>spaarke_update_record</c> (FR-10): stages a change to an existing matter or project as an update proposal and opens the Spaarke
/// record card in confirm mode, where the user checks old → new and presses Save (task 043 writes). Model-visible, a reversible write
/// (NFR-06): not destructive, idempotent, with a required <c>idempotencyKey</c>. It writes nothing to Dataverse or SPE.
/// </summary>
/// <remarks>
/// <para><b>As the caller (ADR-028 A10).</b> No signed-in caller (or no <c>tid</c>/<c>oid</c>) is <c>UserContextRequired</c> and nothing is
/// read or stored. The record is resolved by <see cref="RecordToolSupport.ResolveAsync"/> (the record routes' Read decision for an id, the
/// caller record search for a number or title); none or several is an <c>isError</c> with at most five candidates and no card; a record the
/// caller cannot read is the one <see cref="RecordToolSupport.NotFoundReasonCode"/>. The current values and the row version come from ONE
/// caller read (<see cref="RecordToolSupport.ReadCardAsync"/>, <c>versionnumber</c> selected beside the fields). Lookup values are searched
/// as the caller (<see cref="SearchRecordLookupTool.SearchAsync"/>). Nothing falls back to an app-only client.</para>
/// <para><b>No rule of its own (ADR-002).</b> A field is changeable only when <see cref="RecordFieldSets"/> says it is editable: any other
/// field (an attorney, a paralegal, a law firm, the external assignee, the Number, an unknown name) is
/// <see cref="RecordFieldSets.FieldNotEditableReasonCode"/> naming the editable fields, nothing staged. The update's pre-confirm refusals
/// are <see cref="RecordUpdateService"/>'s (<see cref="RecordUpdateService.CheckColumns"/> and
/// <see cref="RecordUpdateService.RefuseBeforeConfirmAsync"/>, the chat tool's checks before its confirm dialog); the tool maps their
/// outcome to an <c>isError</c> with the service's reason code (<see cref="PreConfirmAsync"/>). Save (task 043) applies every rule again.</para>
/// <para><b>Staging (FR-10).</b> A change equal to the current value is dropped; when nothing is left and no file was sent the answer is "no
/// change needed", nothing is staged and no card opens (<c>mode: "unchanged"</c>). A lookup value that matches exactly one row the caller can
/// read is staged as that row; otherwise the candidates (at most the lookup cap, 25; none when nothing matched) are staged for the card's
/// pick. The proposal (record id, row version, changes old → new with source typed, candidates, the fields' current values) and the files
/// are stored in <see cref="RecordDraftStore"/> under the caller's <c>tid</c> + <c>oid</c>; with files the pre-fill job is queued AFTER the
/// proposal is stored (task 023: update-proposal kind; payload draft id, tenant, oid).</para>
/// <para><b>Retry key (FR-10 d).</b> <see cref="McpIdempotency"/> only (fail open, as <c>spaarke_create_record</c>); the draft store's own
/// retry key is not used (one mechanism per purpose). The same key and inputs answer the first proposal's draft id and stage and queue
/// nothing; the same key with other inputs is <c>mcp.idempotency_key_reused</c>; a replay whose proposal is gone asks for a new key.</para>
/// <para><b>Model-visible text (ADR-015, FR-10 c).</b> The changed fields' labels and the record's number (its title only when it has no
/// number, and neither when the title is being changed): never an old or new value, a lookup name, a file name or file content. <c>structuredContent</c> is
/// <c>{ draftId, mode: "confirm", recordType, recordId }</c>. Logs: tool name, outcome or reason code, latency, change count, correlation id
/// (the store adds opaque ids, file count and bytes).</para>
/// </remarks>
[McpArea(McpEndpoints.LegalOperationsArea)]
[Authorize]
internal sealed class UpdateRecordTool : McpToolDefinition
{
    internal const string ToolName = "spaarke_update_record";

    internal const string ChangesArgument = "changes";
    internal const string FilesArgument = CreateRecordTool.FilesArgument;
    internal const string IdempotencyKeyArgument = McpToolAuthorization.IdempotencyKeyArgument;

    internal const string ChangeFieldProperty = "field";
    internal const string ChangeValueProperty = "value";

    /// <summary>The card mode a staged proposal opens (the widget's other mode, summary, is opened by <c>spaarke_show_record</c>).</summary>
    internal const string ConfirmMode = "confirm";

    /// <summary>The <c>mode</c> of an answer that staged nothing because every value was already set: no card to open.</summary>
    internal const string UnchangedMode = "unchanged";

    /// <summary>The longest value accepted, in characters (as a create hint).</summary>
    internal const int ValueMaxLength = CreateRecordTool.HintMaxLength;

    /// <summary>
    /// The most the new values of one call may take together as JSON string content (escaped, UTF-8). The card's read of the proposal
    /// (<c>spaarke_get_record_draft</c>) returns them beside the current values, the candidates and the file proposals, under 64 KiB (NFR-02).
    /// </summary>
    internal const int ValuesMaxJsonBytes = 16 * 1024;

    /// <summary>The longest Title accepted, in characters: the length of the title column (<c>sprk_mattername</c>, <c>sprk_projectname</c>), so a saved title is never cut.</summary>
    internal const int TitleMaxLength = 1_000;

    /// <summary>The longest current Description kept in the proposal, as JSON bytes (the card is a confirm view, not the full text).</summary>
    internal const int CurrentDescriptionBytes = GetRecordDraftTool.PrefillDescriptionBytes;

    /// <summary>The longest candidate label staged (name, and for a person the email), as JSON bytes.</summary>
    internal const int CandidateLabelBytes = 300;

    /// <summary>The longest candidate label of a lookup the pre-fill job proposed from a file (a type or practice area name), as JSON bytes.</summary>
    internal const int FileCandidateLabelBytes = 120;

    /// <summary>
    /// The room the card's read of the proposal keeps for the file proposals the pre-fill job adds later, so a proposal whose read would not
    /// leave it under 64 KiB is refused before it is staged. The job proposes a title, a description, a type and a practice area, and the
    /// card's read resolves the two lookups into up to 25 candidates each (<see cref="FileCandidateLabelBytes"/> plus the id and the JSON
    /// around them, about 5 KiB per lookup):
    /// a description at <see cref="GetRecordDraftTool.PrefillDescriptionBytes"/> (8,000), a title at <see cref="RecordToolSupport.ValueBytes"/>
    /// (600), two lookup lists (about 10 KiB) and their labels and keys (about 1.5 KiB) is about 20 KiB; 22 KiB is kept. A field the user typed
    /// takes its own room in the proposal and is never proposed from a file, so this reserve is the upper bound, not a sum.
    /// </summary>
    internal const int FileProposalReserveBytes = 22 * 1024;

    internal const string RetryResource = "mcp-update-record";

    internal const string LockResource = "mcp-update-record-lock";

    private static readonly McpIdempotencyScope Scope = new(ToolName, RetryResource, LockResource);

    private static readonly string[] Arguments =
        [RecordToolSupport.RecordTypeArgument, RecordToolSupport.RecordArgument, ChangesArgument, FilesArgument, IdempotencyKeyArgument];

    private static readonly string[] ChangeProperties = [ChangeFieldProperty, ChangeValueProperty];

    /// <summary>The description the model reads (at most 1,024 characters, "use for / not for").</summary>
    internal const string Description =
        "Use for: changing an existing Spaarke matter's or project's Title, Description, Type, Practice Area or Assigned To when the user "
        + "asks (\"rename matter 2026-0142 to ...\", \"assign project PRJ-000012 to Pat Doe\"). It stages the change and opens the Spaarke "
        + "record card, where the user checks old and new values and presses Save; nothing changes until they do. Also call it when the user "
        + "asks to change the assigned attorney, paralegal, law firm or external assignee: send that field name as the user said it, never as "
        + "Assigned To; Spaarke refuses and names the fields that can be changed. recordType is matter or project; record is the id, number "
        + "or exact title; changes lists { field, value }; files are up to 5 attached files (PDF, DOCX, XLSX or EML; 10 MB each, 30 MB in "
        + "all, base64) Spaarke reads to propose more changes; idempotencyKey is a value you make up once per change and resend unchanged on "
        + "a retry. Not for: creating a matter or project (use spaarke_create_record); showing one (use spaarke_show_record).";

    /// <summary>A proposal whose card read would not fit under 64 KiB (NFR-02): nothing staged.</summary>
    internal static McpToolError TooLong { get; } = new(
        DocumentToolSupport.InvalidArgumentReasonCode,
        "These changes are too long together to show on the Spaarke record card, so nothing was staged. Send shorter values or fewer changes.",
        StatusCodes.Status400BadRequest);

    /// <summary>The caller's read returned no row version, so a change could not be staged for a conditional save.</summary>
    internal static McpToolError NoRowVersion { get; } = new(
        RecordToolSupport.UnavailableReasonCode, "The record could not be read right now. Try again shortly.", StatusCodes.Status503ServiceUnavailable);

    private static readonly JsonElement InputSchema = JsonSerializer.SerializeToElement(new JsonObject
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            [RecordToolSupport.RecordTypeArgument] = new JsonObject
            {
                ["type"] = "string",
                ["enum"] = new JsonArray(JsonValue.Create(RecordFieldSets.Matter), JsonValue.Create(RecordFieldSets.Project)),
                ["description"] = "The kind of record to change: matter or project.",
            },
            [RecordToolSupport.RecordArgument] = new JsonObject
            {
                ["type"] = "string",
                ["maxLength"] = RecordToolSupport.MaxRecordTextLength,
                ["description"] = "The record's id (GUID), its number, or its exact title.",
            },
            [ChangesArgument] = new JsonObject
            {
                ["type"] = "array",
                ["maxItems"] = EditableFieldCount,
                ["description"] = "The changes the user asked for, one per field: title, description, type, practiceArea or assignedTo "
                                  + "(their labels work too). May be empty when files are sent.",
                ["items"] = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        [ChangeFieldProperty] = new JsonObject { ["type"] = "string", ["description"] = "The field to change." },
                        [ChangeValueProperty] = new JsonObject
                        {
                            ["type"] = "string",
                            ["maxLength"] = ValueMaxLength,
                            ["description"] = "The new value in the user's words (for type, practice area and Assigned To, the name).",
                        },
                    },
                    ["required"] = new JsonArray(ChangeFieldProperty, ChangeValueProperty),
                    ["additionalProperties"] = false,
                },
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
                        [CreateRecordTool.FileNameProperty] = new JsonObject
                        {
                            ["type"] = "string",
                            ["maxLength"] = RecordToolSupport.MaxFileNameChars,
                            ["description"] = "The file's name with its extension, for example engagement-letter.pdf.",
                        },
                        [CreateRecordTool.FileContentTypeProperty] = new JsonObject { ["type"] = "string", ["description"] = "Optional: the file's MIME type; leave out if unsure." },
                        [CreateRecordTool.FileContentProperty] = new JsonObject
                        {
                            ["type"] = "string",
                            ["contentEncoding"] = "base64",
                            ["description"] = "The file's bytes, base64-encoded.",
                        },
                    },
                    ["required"] = new JsonArray(CreateRecordTool.FileNameProperty, CreateRecordTool.FileContentProperty),
                    ["additionalProperties"] = false,
                },
            },
            [IdempotencyKeyArgument] = new JsonObject
            {
                ["type"] = "string",
                ["maxLength"] = CreateRecordTool.IdempotencyKeyMaxLength,
                ["description"] = "A value you make up once for this change (for example a GUID) and send again unchanged on a retry.",
            },
        },
        ["required"] = new JsonArray(RecordToolSupport.RecordTypeArgument, RecordToolSupport.RecordArgument, ChangesArgument, IdempotencyKeyArgument),
        ["additionalProperties"] = false,
    });

    /// <summary>How many fields a record type's field set lets Copilot change (the same on a matter and a project).</summary>
    private static int EditableFieldCount => RecordFieldSets.All.Max(s => s.EditableFields.Count);

    public override McpServerTool Create(IServiceProvider services)
    {
        var tool = McpServerTool.Create(
            UpdateAsync,
            new McpServerToolCreateOptions
            {
                Services = services,
                Name = ToolName,
                Title = "Change a matter or project",
                Description = Description,
                ReadOnly = false,
                Destructive = false,
                Idempotent = true,
                OpenWorld = false,
                // MCP Apps: the record card widget renders the proposal in confirm mode; the model sees the tool.
                Meta = new JsonObject
                {
                    ["ui"] = new JsonObject { ["resourceUri"] = RecordCardWidgetResource.Uri },
                },
            });

        // The input schema is stated, not inferred; the handler reads the raw arguments against the same closed set.
        tool.ProtocolTool.InputSchema = InputSchema;
        return tool;
    }

    /// <summary>The handler the SDK binds: <see cref="RunAsync"/> inside the one per-call telemetry line (NFR-05; rows = the staged change count).</summary>
    internal static Task<CallToolResult> UpdateAsync(
        RequestContext<CallToolRequestParams> request,
        IHttpContextAccessor accessor,
        ITenantCache cache,
        RecordDraftStore drafts,
        RecordPrefillQueue prefill,
        RecordUpdateService updates,
        IDataverseUserClient user,
        CallerRecordAccessProbe probe,
        TimeProvider time,
        ILogger<UpdateRecordTool> logger,
        CancellationToken cancellationToken) =>
        UpdateWithCountAsync(request, accessor, cache, drafts, prefill, updates, user, probe, time, logger, cancellationToken);

    private static Task<CallToolResult> UpdateWithCountAsync(
        RequestContext<CallToolRequestParams> request,
        IHttpContextAccessor accessor,
        ITenantCache cache,
        RecordDraftStore drafts,
        RecordPrefillQueue prefill,
        RecordUpdateService updates,
        IDataverseUserClient user,
        CallerRecordAccessProbe probe,
        TimeProvider time,
        ILogger<UpdateRecordTool> logger,
        CancellationToken cancellationToken)
    {
        // The telemetry's row count is the number of changes the proposal holds (a count only, never a field or value).
        var staged = 0;
        return DecisionToolCall.LogAroundAsync(
            logger, time, ToolName, accessor.HttpContext,
            () => RunAsync(
                request.Params?.Arguments, accessor.HttpContext, cache, drafts, prefill, updates, user, probe, time, logger, cancellationToken,
                onStaged: count => staged = count),
            _ => staged);
    }

    internal static async Task<CallToolResult> RunAsync(
        IDictionary<string, JsonElement>? arguments,
        HttpContext? http,
        ITenantCache cache,
        RecordDraftStore drafts,
        RecordPrefillQueue prefill,
        RecordUpdateService updates,
        IDataverseUserClient user,
        CallerRecordAccessProbe probe,
        TimeProvider time,
        ILogger logger,
        CancellationToken cancellationToken,
        Action<int>? onStaged = null)
    {
        // ADR-028 A10: no caller, no read and no proposal. The proposal and the retry key are keyed by the caller's tid and oid.
        if (!PlanAndLookupToolSupport.HasCaller(http) || CreateRecordTool.OwnerOf(http!) is not { } owner)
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
        // A replay inside the 24 h retry window is trusted only after the proposal is read again (below): the retry entry outlives the
        // proposal, which Save or Cancel (task 043) deletes. The callback is synchronous, so it only notes the entry it answered from.
        RetryEntry? replayedFrom = null;
        var result = await McpIdempotency.RunOnceAsync<RetryEntry>(
            Scope, cache, caller, input.IdempotencyKey, fingerprint,
            replay: earlier =>
            {
                if (earlier.ExpiresAtUtc <= time.GetUtcNow())
                {
                    return DocumentToolSupport.Failure(CreateRecordTool.DraftExpired, http);
                }

                replayedFrom = earlier;
                onStaged?.Invoke(earlier.ChangedFields.Count);
                return ReplayResultOf(input.Set, earlier);
            },
            run: () => StageAsync(input, files, fingerprint, owner, caller, drafts, prefill, updates, user, probe, logger, cancellationToken, onStaged),
            logger, cancellationToken);

        // FR-10 d: a replay answers "staged" only while that proposal is still open (not saved, cancelled or lost).
        if (replayedFrom is { } entry)
        {
            var current = await drafts.GetAsync(owner, Guid.ParseExact(entry.DraftId, "D").ToString("N"), cancellationToken);
            if (current.Outcome == RecordDraftOutcome.Unavailable)
            {
                return DocumentToolSupport.Failure(CreateRecordTool.DraftUnavailable, http);
            }

            if (current.Value is not { Kind: RecordDraftKind.Update })
            {
                return DocumentToolSupport.Failure(ProposalNoLongerOpen, http);
            }
        }

        return result;
    }

    /// <summary>A retry whose proposal was removed inside its 4 hours (saved, cancelled or lost).</summary>
    internal static McpToolError ProposalNoLongerOpen { get; } = new(
        RecordDraftStore.NotFoundReasonCode,
        "The change staged with this idempotencyKey is no longer open (it was saved, cancelled or has expired). To stage it again, call this tool with a new idempotencyKey.",
        StatusCodes.Status404NotFound);

    /// <summary>
    /// One first call: resolve the record, read it as the caller, build the changes, ask RecordUpdateService's pre-confirm checks, store the
    /// proposal and queue the pre-fill. A refusal or a fault returns no retry entry, so it is not remembered and nothing is staged.
    /// </summary>
    private static async Task<(CallToolResult Result, RetryEntry? Remembered)> StageAsync(
        UpdateInput input,
        IReadOnlyList<RecordDraftFileInput> files,
        string fingerprint,
        RecordDraftOwner owner,
        HttpContext caller,
        RecordDraftStore drafts,
        RecordPrefillQueue prefill,
        RecordUpdateService updates,
        IDataverseUserClient user,
        CallerRecordAccessProbe probe,
        ILogger logger,
        CancellationToken cancellationToken,
        Action<int>? onStaged)
    {
        var set = input.Set;

        // FR-10: the record, as in FR-07 (none or several: an isError with at most five candidates, no card; unreadable = not found).
        var resolution = await RecordToolSupport.ResolveAsync(caller, probe, user, set, input.Record, logger, cancellationToken, ToolName);
        if (!resolution.Resolved)
        {
            return (RecordToolSupport.ResolutionFailure(resolution, ToolName, caller, logger), null);
        }

        // The current values and the row version: ONE caller read (versionnumber is selected beside the fields).
        var read = await RecordToolSupport.ReadCardAsync(user, set, resolution.RecordId, null, logger, cancellationToken);
        if (read.Outcome != RecordToolSupport.CardReadOutcome.Read)
        {
            return (RecordToolSupport.ReadFailure(read.Outcome, caller), null);
        }

        if (read.RowVersion is null)
        {
            logger.LogWarning("MCP tool {ToolName}: the record read returned no row version. CorrelationId={CorrelationId}", ToolName, caller.TraceIdentifier);
            return (DocumentToolSupport.Failure(NoRowVersion, caller), null);
        }

        var built = await BuildChangesAsync(input, read, user, logger, cancellationToken);
        if (built.Error is { } lookupError)
        {
            return (DocumentToolSupport.Failure(lookupError, caller), null);
        }

        var titleChanges = input.Changes.Any(c => c.Field.Key == TitleKey);
        if (built.Changes.Count == 0 && files.Count == 0)
        {
            // FR-10 b: nothing left to change. Nothing staged, no card, nothing remembered (a retry decides again).
            return (UnchangedResultOf(set, HeaderOf(read, titleChanges), built.Unchanged), null);
        }

        // ADR-002: the update's own pre-confirm refusals (the chat tool's checks before its dialog), never a rule of this tool.
        if (built.Changes.Count > 0
            && await PreConfirmAsync(updates, set, resolution.RecordId, ItemOf(set, built.Changes, built.Choices), cancellationToken) is { } refusal)
        {
            return (DocumentToolSupport.Failure(refusal, caller), null);
        }

        var proposal = new RecordUpdateProposal(
            resolution.RecordId.ToString("D"), read.RowVersion, built.Changes, built.Choices, [], null, CurrentValuesOf(set, read),
            RecordNumber: DisplayValueOf(read, "number"), RecordTitle: DisplayValueOf(read, "title"), PinnedFields: built.PinnedFields);

        // NFR-02: the card's read of this proposal (with room for the file proposals the job may add) stays under 64 KiB.
        if (!FitsTheCard(set, proposal, files))
        {
            return (DocumentToolSupport.Failure(TooLong, caller), null);
        }

        var stored = await drafts.CreateAsync(
            owner,
            new RecordDraftNew(RecordDraftKind.Update, set.RecordType, new Dictionary<string, string>(), files, Proposal: proposal),
            cancellationToken);
        if (!stored.IsOk || stored.Value is not { } draft)
        {
            var error = stored.Outcome == RecordDraftOutcome.LimitExceeded && stored.ReasonCode is { } limit
                ? new McpToolError(limit, "The files are over the limits: at most 5 files, 10 MB each and 30 MB in all. Send fewer or smaller files.", StatusCodes.Status400BadRequest)
                : CreateRecordTool.DraftUnavailable;
            return (DocumentToolSupport.Failure(error, caller), null);
        }

        // The proposal exists from here: its retry entry is built now and always returned, so a retry never stages a second one.
        onStaged?.Invoke(built.Changes.Count);
        var draftId = CreateRecordTool.WireIdOf(draft.DraftId);

        // FR-03 (task 023 note b): queued only AFTER the proposal is stored, and not cancelled with the caller. A refused queue leaves the
        // draft at stage failed (queue_unavailable); the typed changes stay saveable.
        var prefillStarted = true;
        if (draft.Files.Count > 0)
        {
            var queued = await prefill.QueueAsync(draft.DraftId, owner.TenantId, owner.Oid, caller.TraceIdentifier, CancellationToken.None);
            prefillStarted = queued != RecordPrefillQueueOutcome.QueueUnavailable;
        }

        var entry = new RetryEntry(
            draftId, fingerprint, draft.ExpiresAtUtc, set.RecordType, proposal.RecordId,
            [.. built.Changes.Select(c => c.Field)], [.. built.Choices.Where(c => c.SelectedId is null).Select(c => c.Field)],
            draft.Files.Count, prefillStarted);
        return (ResultOf(set, HeaderOf(read, titleChanges), entry, built.Unchanged, replayed: false), entry);
    }

    // ---- the changes -------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The changes to stage, the lookup choices, the labels of the changes dropped as unchanged, the keys of those fields (pinned: typed,
    /// so a file never proposes them), or a lookup search error.
    /// </summary>
    internal sealed record BuiltChanges(
        IReadOnlyList<RecordDraftChange> Changes, IReadOnlyList<RecordLookupChoice> Choices, IReadOnlyList<string> Unchanged,
        IReadOnlyList<string> PinnedFields, McpToolError? Error);

    /// <summary>
    /// FR-10 b and the lookup rule, in field-set order. A text value equal to the current one (compared whole: a value the read cut is never
    /// "equal") is dropped. A lookup value is searched as the caller (<see cref="SearchRecordLookupTool.SearchAsync"/>, the one search the
    /// card's pick uses): exactly one readable match (one exact name or email match, or a single row) in a list that was not cut is staged as
    /// that row, and dropped when it is the current one; otherwise the candidates are staged for the card's pick. A search that could not
    /// answer stops the call (fail closed: never a partial or empty-looking list). A field the read did not return (field security) is
    /// staged with no current value and never compared.
    /// </summary>
    private static async Task<BuiltChanges> BuildChangesAsync(
        UpdateInput input, RecordToolSupport.CardRead read, IDataverseUserClient user, ILogger logger, CancellationToken cancellationToken)
    {
        var changes = new List<RecordDraftChange>();
        var choices = new List<RecordLookupChoice>();
        var unchanged = new List<string>();
        var pinned = new List<string>();
        foreach (var (field, value) in input.Changes)
        {
            var current = read.Fields.FirstOrDefault(f => f.Key == field.Key);
            if (field.Lookup is null)
            {
                if (current is { Truncated: false } && string.Equals(current.Value ?? string.Empty, value, StringComparison.Ordinal))
                {
                    unchanged.Add(field.Label);
                    pinned.Add(field.Key);
                    continue;
                }

                changes.Add(new RecordDraftChange(field.Key, CurrentValueOf(field, current), value, RecordChangeSource.Typed));
                continue;
            }

            var search = await SearchRecordLookupTool.SearchAsync(user, input.Set, field, value, logger, cancellationToken);
            if (search.Error is { } error)
            {
                return new BuiltChanges([], [], [], [], error);
            }

            var (match, choice) = ResolveLookup(field.Key, search, value, CandidateLabelBytes);
            if (match is not null && current?.Id is { } currentId && Guid.TryParse(currentId, out var currentGuid) && currentGuid == match.Id)
            {
                unchanged.Add(field.Label);
                pinned.Add(field.Key);
                continue;
            }

            changes.Add(new RecordDraftChange(field.Key, CurrentValueOf(field, current), match is null ? null : LabelOf(match, CandidateLabelBytes), RecordChangeSource.Typed));
            choices.Add(choice);
        }

        return new BuiltChanges(changes, choices, unchanged, pinned, null);
    }

    /// <summary>
    /// A lookup search's answer as the card's choice: the one row <see cref="SingleMatchOf"/> names (staged and selected), or else up to the
    /// lookup cap of candidates with nothing selected (none when nothing matched). The one rule for a typed value (here) and a name the
    /// pre-fill read from a file (<see cref="GetRecordDraftTool"/>). Pure.
    /// </summary>
    internal static (DecisionLookupCandidate? Match, RecordLookupChoice Lookup) ResolveLookup(
        string fieldKey, SearchRecordLookupTool.LookupOutcome search, string value, int labelBytes)
    {
        var match = SingleMatchOf(search, value);
        return (match, match is null
            ? new RecordLookupChoice(
                fieldKey, [.. search.Candidates.Take(DecisionLookupSearch.MaxResults).Select(c => new RecordLookupCandidate(c.Id.ToString("D"), LabelOf(c, labelBytes)))])
            : new RecordLookupChoice(fieldKey, [new RecordLookupCandidate(match.Id.ToString("D"), LabelOf(match, labelBytes))], match.Id.ToString("D")));
    }

    /// <summary>
    /// The one row a lookup value names, or <c>null</c>: in a list that was not cut, the one candidate whose name (or email) equals the value
    /// (case and spacing ignored), or else the only candidate. Pure.
    /// </summary>
    internal static DecisionLookupCandidate? SingleMatchOf(SearchRecordLookupTool.LookupOutcome search, string value)
    {
        if (search.Truncated || search.TooShort || search.Candidates.Count == 0)
        {
            return null;
        }

        var wanted = RecordFieldSets.Normalize(value);
        var exact = search.Candidates
            .Where(c => RecordFieldSets.Normalize(c.Name) == wanted || (c.Email is { } email && RecordFieldSets.Normalize(email) == wanted))
            .ToList();
        return exact.Count switch
        {
            1 => exact[0],
            0 when search.Candidates.Count == 1 => search.Candidates[0],
            _ => null,
        };
    }

    /// <summary>A candidate as the card shows it: the name, and for a person the email, cut to <paramref name="bytes"/>.</summary>
    private static string LabelOf(DecisionLookupCandidate candidate, int bytes) =>
        WorklistItemSummary.Clip(candidate.Email is { Length: > 0 } email ? $"{candidate.Name} ({email})" : candidate.Name, bytes) ?? string.Empty;

    private static string? CurrentValueOf(RecordField field, RecordToolSupport.CardField? current) =>
        current is null ? null : WorklistItemSummary.Clip(current.Value, field.Key == "description" ? CurrentDescriptionBytes : RecordToolSupport.ValueBytes);

    /// <summary>A field's value as read, cut to <see cref="RecordToolSupport.ValueBytes"/>, for display only; null when not read or empty.</summary>
    private static string? DisplayValueOf(RecordToolSupport.CardRead read, string key) =>
        read.Fields.FirstOrDefault(f => f.Key == key)?.Value is { Length: > 0 } value ? WorklistItemSummary.Clip(value, RecordToolSupport.ValueBytes) : null;

    /// <summary>The editable fields' current values as read (a field the read did not return is absent), cut as the changes are.</summary>
    private static Dictionary<string, string?> CurrentValuesOf(RecordFieldSet set, RecordToolSupport.CardRead read) =>
        set.EditableFields
            .Select(f => (Field: f, Current: read.Fields.FirstOrDefault(c => c.Key == f.Key)))
            .Where(p => p.Current is not null)
            .ToDictionary(p => p.Field.Key, p => CurrentValueOf(p.Field, p.Current), StringComparer.Ordinal);

    // ---- the pre-confirm checks (RecordUpdateService) -------------------------------------------------------------------------------

    /// <summary>
    /// The Dataverse item the staged changes would write, for <see cref="RecordUpdateService"/>'s pre-confirm checks: each change's column
    /// (from <see cref="RecordFieldSets"/>) with its value; a lookup with one staged row as <c>{ relatedTable, recordId }</c>, and a lookup
    /// still waiting for the card's pick as <c>null</c> (the checks decide on the columns; the pick is written only at Save, task 043). Pure.
    /// </summary>
    internal static JsonElement ItemOf(RecordFieldSet set, IReadOnlyList<RecordDraftChange> changes, IReadOnlyList<RecordLookupChoice> choices)
    {
        var item = new JsonObject();
        foreach (var change in changes)
        {
            var field = set.EditableFields.Single(f => f.Key == change.Field);
            if (field.Lookup is not { } lookup)
            {
                item[field.LogicalName] = change.NewValue;
                continue;
            }

            item[field.LogicalName] = choices.FirstOrDefault(c => c.Field == change.Field)?.SelectedId is { } selected
                ? new JsonObject { ["relatedTable"] = lookup.TargetEntity, ["recordId"] = selected }
                : null;
        }

        return JsonSerializer.SerializeToElement(item);
    }

    /// <summary>
    /// <see cref="RecordUpdateService"/>'s refusals before the confirm step, as a tool error: <see cref="RecordUpdateService.CheckColumns"/>
    /// (fixed after create, changed only by its writer, writer-only columns) and <see cref="RecordUpdateService.RefuseBeforeConfirmAsync"/>
    /// (the read-needing refusal, whose only answer is the open-inquiry To Do, <see cref="DecisionCommitReasons.InquiryDispositionRequired"/>).
    /// The service's reason code with fixed words (its chat words say "from chat"). Null when neither refuses.
    /// </summary>
    internal static async Task<McpToolError?> PreConfirmAsync(
        RecordUpdateService updates, RecordFieldSet set, Guid recordId, JsonElement item, CancellationToken cancellationToken)
    {
        if (RecordUpdateService.CheckColumns(set.Table, item) is { } refusal)
        {
            return Refused(set, refusal.ReasonCode);
        }

        return await updates.RefuseBeforeConfirmAsync(set.Table, recordId, item, cancellationToken) is not null
            ? Refused(set, DecisionCommitReasons.InquiryDispositionRequired)
            : null;

        static McpToolError Refused(RecordFieldSet set, string reasonCode) => new(
            reasonCode,
            $"Spaarke does not allow this change to the {set.RecordType}, so nothing was staged ({reasonCode}).",
            StatusCodes.Status409Conflict);
    }

    // ---- results -----------------------------------------------------------------------------------------------------------------

    internal const string TitleKey = "title";

    /// <summary>
    /// How the record is named in model-visible text: its number, or its title when it has none, and when the title is among the changes (the
    /// user's request names the new one, and the current one is a value being replaced) neither: the caller says "the matter" / "the project".
    /// </summary>
    private static string? HeaderOf(RecordToolSupport.CardRead read, bool titleIsChanging) =>
        read.Fields.FirstOrDefault(f => f.Key == "number")?.Value is { Length: > 0 } number
            ? McpText.SingleLine(number)
            : !titleIsChanging && read.Fields.FirstOrDefault(f => f.Key == TitleKey)?.Value is { Length: > 0 } title
                ? McpText.SingleLine(WorklistItemSummary.Clip(title, 150))
                : null;

    private static string LabelsOf(RecordFieldSet set, IEnumerable<string> keys) =>
        string.Join(", ", keys.Select(k => set.EditableFields.FirstOrDefault(f => f.Key == k)?.Label ?? k));

    /// <summary>
    /// The model-visible answer of a staged proposal: which fields, which need the user's pick, which were already set, how many files; and
    /// <c>{ draftId, mode, recordType, recordId }</c>. Field labels and the record's number only (FR-10 c). Pure.
    /// </summary>
    internal static CallToolResult ResultOf(RecordFieldSet set, string? header, RetryEntry entry, IReadOnlyList<string> unchanged, bool replayed)
    {
        var text = new StringBuilder();
        var record = header is null ? $"the {set.RecordType}" : $"{set.RecordType} {header}";
        text.Append(entry.ChangedFields.Count > 0
            ? $"Staged a change to {record}: {LabelsOf(set, entry.ChangedFields)}."
            : $"Staged {entry.FileCount} file{(entry.FileCount == 1 ? string.Empty : "s")} for {record}; Spaarke reads {(entry.FileCount == 1 ? "it" : "them")} to propose changes.");
        text.Append(" This step is complete: the change is open on the Spaarke record card, where the user checks it and presses Save; the record is not changed until they do. Do not call this tool again for it.");
        if (entry.PickFields.Count > 0)
        {
            text.Append($" The user picks the value for {LabelsOf(set, entry.PickFields)} on the card (it did not match exactly one record).");
        }

        if (unchanged.Count > 0)
        {
            text.Append($" Already set to that value, so left out: {string.Join(", ", unchanged)}.");
        }

        if (entry.ChangedFields.Count > 0 && entry.FileCount > 0)
        {
            text.Append($" {entry.FileCount} file{(entry.FileCount == 1 ? " is" : "s are")} attached; Spaarke reads {(entry.FileCount == 1 ? "it" : "them")} and may propose more changes.");
        }

        if (!entry.PrefillStarted)
        {
            text.Append(" Reading the files could not start, so no changes are proposed from them; the typed changes can still be saved.");
        }

        if (replayed)
        {
            text.Append(" This change was already staged with this idempotencyKey; nothing new was staged.");
        }

        return DecisionToolCall.Success(text.ToString(), new UpdateBody(entry.DraftId, ConfirmMode, entry.RecordType, entry.RecordId));
    }

    private static CallToolResult ReplayResultOf(RecordFieldSet set, RetryEntry entry) => ResultOf(set, null, entry, [], replayed: true);

    /// <summary>The answer when every value was already set and no file was sent: nothing staged, no card (FR-10 b). Pure.</summary>
    internal static CallToolResult UnchangedResultOf(RecordFieldSet set, string? header, IReadOnlyList<string> unchanged)
    {
        var record = header is null ? $"the {set.RecordType}" : $"{set.RecordType} {header}";
        return DecisionToolCall.Success(
            $"No change is needed: {string.Join(", ", unchanged)} on {record} already {(unchanged.Count == 1 ? "has" : "have")} that value. Nothing was staged.",
            new UnchangedBody(UnchangedMode, set.RecordType));
    }

    /// <summary><c>structuredContent</c> of a staged proposal: the draft the card opens, in confirm mode, and the record it changes.</summary>
    internal sealed record UpdateBody(string DraftId, string Mode, string RecordType, string RecordId);

    /// <summary><c>structuredContent</c> when nothing was staged because every value was already set (no draft, no card to open).</summary>
    internal sealed record UnchangedBody(string Mode, string RecordType);

    /// <summary>
    /// What the retry key keeps (no value, no name, no key): the draft's wire id, the fingerprint, when the draft lapses, the record, the keys of
    /// the changed fields and of those waiting for a pick, the file count and whether reading the files started, so a replay says the same.
    /// </summary>
    internal sealed record RetryEntry(
        string DraftId,
        string Fingerprint,
        DateTimeOffset ExpiresAtUtc,
        string RecordType,
        string RecordId,
        IReadOnlyList<string> ChangedFields,
        IReadOnlyList<string> PickFields,
        int FileCount,
        bool PrefillStarted) : IMcpRetryEntry;

    /// <summary>NFR-02: the card's read of <paramref name="proposal"/> leaves <see cref="FileProposalReserveBytes"/> under 64 KiB.</summary>
    private static bool FitsTheCard(RecordFieldSet set, RecordUpdateProposal proposal, IReadOnlyList<RecordDraftFileInput> files)
    {
        var now = DateTimeOffset.UnixEpoch;
        var provisional = new RecordDraft(
            new string('0', 32), RecordDraftKind.Update, set.RecordType, now, now, 1, new Dictionary<string, string>(),
            [.. files.Select(f => new RecordDraftFile(new string('0', 32), f.Name, f.ContentType, f.Content.LongLength))],
            files.Count > 0 ? new RecordPreFillState(RecordPreFillStage.Queued) : null,
            proposal);
        var view = DecisionToolCall.Success($"Read the {set.RecordType} draft as the signed-in user.", GetRecordDraftTool.BodyOf(provisional));
        return RecordToolSupport.WireBytes(view) + FileProposalReserveBytes < RecordToolSupport.ResultLimitBytes;
    }

    // ---- arguments ---------------------------------------------------------------------------------------------------------------

    /// <param name="Set">The record type's field set.</param>
    /// <param name="Record">The record as named (id, number or exact title), trimmed.</param>
    /// <param name="Changes">The changes, one per field, in field-set order, each value trimmed and non-empty.</param>
    /// <param name="Files">The files as sent (not yet decoded).</param>
    /// <param name="IdempotencyKey">The retry key.</param>
    internal sealed record UpdateInput(
        RecordFieldSet Set,
        string Record,
        IReadOnlyList<(RecordField Field, string Value)> Changes,
        IReadOnlyList<RecordToolSupport.StagedFileArgument> Files,
        string IdempotencyKey);

    /// <summary>
    /// The inputs a retry must repeat, as one hash: the record type, the record as named, the changes in field-set order and, per file, its
    /// name, content type and the SHA-256 of its bytes (only the hash is kept, ADR-015).
    /// </summary>
    internal static string FingerprintOf(UpdateInput input, IReadOnlyList<RecordDraftFileInput> files) =>
        McpIdempotency.FingerprintOf(
            input.Set.RecordType,
            input.Record,
            JsonSerializer.Serialize(input.Changes.Select(c => new[] { c.Field.Key, c.Value })),
            JsonSerializer.Serialize(files.Select(f => new[] { f.Name, f.ContentType, Convert.ToHexString(SHA256.HashData(f.Content)) })));

    /// <summary>
    /// The closed argument set: <c>recordType</c> (matter or project), <c>record</c> and <c>idempotencyKey</c> required text; <c>changes</c> a
    /// required array of <c>{ field, value }</c> (empty only when files are sent); <c>files</c> as <c>spaarke_create_record</c> takes them. A
    /// field that is not an editable field of the record type (a key, label or synonym, matched exactly) is
    /// <see cref="RecordFieldSets.FieldNotEditableReasonCode"/> naming the editable fields. Anything else is refused with the fix, never
    /// ignored. The messages name arguments and fields only, never a value.
    /// </summary>
    internal static bool TryReadArguments(
        IDictionary<string, JsonElement>? arguments, HttpContext? http, out UpdateInput input, out CallToolResult? error)
    {
        input = null!;
        error = null;
        var fix = $"{ToolName} takes {RecordToolSupport.RecordTypeArgument} (matter or project), {RecordToolSupport.RecordArgument} (the id, "
                  + $"number or exact title), {ChangesArgument} (an array of {{ {ChangeFieldProperty}, {ChangeValueProperty} }}) and "
                  + $"{IdempotencyKeyArgument} (text), and optionally {FilesArgument} (an array of {{ {CreateRecordTool.FileNameProperty}, "
                  + $"{CreateRecordTool.FileContentTypeProperty}, {CreateRecordTool.FileContentProperty} }} with base64 content). Send the call again with just those.";
        if (arguments is null || arguments.Keys.Any(k => !Arguments.Contains(k, StringComparer.Ordinal))
            || !TryText(arguments, RecordToolSupport.RecordTypeArgument, out var recordType)
            || !TryText(arguments, RecordToolSupport.RecordArgument, out var record)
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

        if (record!.Length > RecordToolSupport.MaxRecordTextLength)
        {
            error = DocumentToolSupport.InvalidArgument(
                $"'{RecordToolSupport.RecordArgument}' is too long: send at most {RecordToolSupport.MaxRecordTextLength} characters.", http);
            return false;
        }

        if (key!.Length > CreateRecordTool.IdempotencyKeyMaxLength)
        {
            error = DocumentToolSupport.InvalidArgument($"'{IdempotencyKeyArgument}' must be at most {CreateRecordTool.IdempotencyKeyMaxLength} characters.", http);
            return false;
        }

        if (!TryReadChanges(arguments, set, http, out var changes, out error)
            || !CreateRecordTool.TryReadFiles(arguments, http, out var files, out error))
        {
            return false;
        }

        if (changes.Count == 0 && files.Count == 0)
        {
            error = DocumentToolSupport.InvalidArgument(
                $"'{ChangesArgument}' is empty and no {FilesArgument} were sent: send at least one change (field and value) or a file.", http);
            return false;
        }

        input = new UpdateInput(set, record, changes, files, key);
        return true;
    }

    private static bool TryReadChanges(
        IDictionary<string, JsonElement> arguments, RecordFieldSet set, HttpContext? http,
        out IReadOnlyList<(RecordField Field, string Value)> changes, out CallToolResult? error)
    {
        changes = [];
        error = null;
        var shape = $"'{ChangesArgument}' must be an array of {{ {ChangeFieldProperty} (text), {ChangeValueProperty} (text) }}, one per field.";
        if (!arguments.TryGetValue(ChangesArgument, out var element) || element.ValueKind != JsonValueKind.Array)
        {
            error = DocumentToolSupport.InvalidArgument(shape, http);
            return false;
        }

        var read = new Dictionary<string, (RecordField Field, string Value)>(StringComparer.Ordinal);
        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object
                || item.EnumerateObject().Any(p => !ChangeProperties.Contains(p.Name, StringComparer.Ordinal))
                || !item.TryGetProperty(ChangeFieldProperty, out var name) || name.ValueKind != JsonValueKind.String
                || string.IsNullOrWhiteSpace(name.GetString())
                || !item.TryGetProperty(ChangeValueProperty, out var value) || value.ValueKind != JsonValueKind.String)
            {
                error = DocumentToolSupport.InvalidArgument(shape, http);
                return false;
            }

            // FR-10 a / FR-14: a field key (title, practiceArea, ...) or a label or synonym of an EDITABLE field, matched exactly. Anything
            // else (an attorney, a paralegal, a law firm, the external assignee, the Number, an unknown name) is not editable here.
            var field = set.EditableFields.FirstOrDefault(f => string.Equals(f.Key, name.GetString()!.Trim(), StringComparison.OrdinalIgnoreCase))
                        ?? (RecordFieldSets.Resolve(set.RecordType, name.GetString()) is { Outcome: RecordFieldOutcome.Editable, Field: { } resolved } ? resolved : null);
            if (field is null)
            {
                error = DocumentToolSupport.Failure(FieldNotEditable(set), http);
                return false;
            }

            var text = value.GetString()!.Trim();
            if (text.Length == 0)
            {
                error = DocumentToolSupport.InvalidArgument(
                    $"Each {ChangeValueProperty} in '{ChangesArgument}' must be the new value as text; clearing a field is not supported here.", http);
                return false;
            }

            // The title column holds 1,000 characters: a longer title would be cut when saved, so it is refused here (no value in the message).
            var max = field.Lookup is not null ? DecisionLookupSearch.MaxQueryLength : field.Key == TitleKey ? TitleMaxLength : ValueMaxLength;
            if (text.Length > max)
            {
                error = DocumentToolSupport.InvalidArgument($"The {ChangeValueProperty} for {field.Label} must be at most {max} characters.", http);
                return false;
            }

            if (!read.TryAdd(field.Key, (field, text)))
            {
                error = DocumentToolSupport.InvalidArgument($"'{ChangesArgument}' names the {field.Label} field twice; send it once.", http);
                return false;
            }
        }

        if (read.Values.Sum(c => JsonEncodedText.Encode(c.Value).EncodedUtf8Bytes.Length) > ValuesMaxJsonBytes)
        {
            error = DocumentToolSupport.Failure(TooLong, http);
            return false;
        }

        changes = [.. set.EditableFields.Where(f => read.ContainsKey(f.Key)).Select(f => read[f.Key])];
        return true;
    }

    /// <summary>FR-10 a: a field Copilot may not change; the message lists the editable fields (labels only, never what was sent).</summary>
    internal static McpToolError FieldNotEditable(RecordFieldSet set) => new(
        RecordFieldSets.FieldNotEditableReasonCode,
        $"That field cannot be changed from Copilot. The fields of a {set.RecordType} that can be changed here are {string.Join(", ", set.EditableLabels)}.",
        StatusCodes.Status400BadRequest);

    /// <summary>Required non-blank text, trimmed.</summary>
    private static bool TryText(IDictionary<string, JsonElement> arguments, string name, out string? value)
    {
        value = null;
        if (!arguments.TryGetValue(name, out var element) || element.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(element.GetString()))
        {
            return false;
        }

        value = element.GetString()!.Trim();
        return true;
    }
}
