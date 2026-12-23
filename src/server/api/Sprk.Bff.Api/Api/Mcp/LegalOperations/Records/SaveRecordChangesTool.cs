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
using Sprk.Bff.Api.Services.Records;

namespace Sprk.Bff.Api.Api.Mcp.LegalOperations.Records;

// =====================================================================================================================
// spaarkeai-mcp-bff-api-r3 task 043 (spec FR-12 a-d, FR-11, FR-15 b/d, NFR-01, NFR-02, NFR-04, NFR-05, NFR-06, NFR-08; ADR-002, ADR-007,
// ADR-009, ADR-015, ADR-028 A10, ADR-044). ADR tension path A (owner D-003): the update tools wrap RecordUpdateService; there is no REST
// update route.
//
// PLACEMENT JUSTIFICATION (CLAUDE.md section 10; .claude/constraints/bff-extensions.md; spec "Placement & New Components"). A thin
// app-only MCP adapter inside the BFF on the existing /mcp/legal-operations host, over services that already exist: RecordUpdateService
// (task 041, versioned mode), the staged-file save (task 022, StagedDocumentPersistService), the draft store (task 011), the caller's card
// read (RecordToolSupport, task 012) and the retry key (McpIdempotency). No package, no DI registration (found by [McpArea]), no
// background work, no AI-internal type.
//
// COMPONENT JUSTIFICATION (CLAUDE.md section 11).
//   Existing: RecordUpdateService (the one owner of the update rules, shared with the Console chat), spaarke_commit_record_create (task 026:
//     the app-only write behind a widget, its once-per-draft key, deadline and discard), StagedDocumentPersistService, RecordDraftStore.
//   Extension: the update rules, the write and the file save are those services'; this tool adds only the closed argument check, the
//     "write only what the card ticked, from the proposal" selection, the re-check of each picked lookup row as the caller, the draft
//     delete and the card's result. Separate from spaarke_update_record because a model-visible tool must not write (NFR-04).
//   Cost of doing nothing: the record card's Save has nothing to call, so no Copilot change to a matter or project is ever saved (FR-12,
//     success criterion 5) and a file the user said Yes to is never stored (success criterion 6); Cancel leaves the proposal in the cache.
// =====================================================================================================================

/// <summary>
/// <c>spaarke_save_record_changes</c> (FR-12, FR-11 c, FR-15 b): what the record card calls when the user presses Save (action <c>save</c>,
/// the default) or Cancel (action <c>discard</c>) on an update proposal that <c>spaarke_update_record</c> staged. App-only
/// (<c>_meta.ui.visibility</c> exactly <c>["app"]</c>; <see cref="McpToolAuthorization.AppOnlyTools"/>): the model never calls it.
/// </summary>
/// <remarks>
/// <para><b>As the caller (ADR-028 A10, FR-15 d).</b> No signed-in caller (or no <c>tid</c>/<c>oid</c>) is <c>UserContextRequired</c>
/// before anything is read. The proposal is read under the verified token's <c>tid</c> + <c>oid</c> + draft id
/// (<see cref="RecordDraftStore.GetAsync"/>): another caller's, another tenant's, an expired or an unknown proposal is
/// <see cref="RecordDraftStore.NotFoundReasonCode"/> and nothing is written. The table and the record are the PROPOSAL's, never an argument.</para>
/// <para><b>Only what the card ticked, from the proposal.</b> <c>fields</c> names the field keys the user left ticked; the server's own
/// <c>included</c> flags are never read. A field is written only when it is an editable field of <see cref="RecordFieldSets"/> (the Copilot
/// write allow-list) AND a row the card was shown (<see cref="GetRecordDraftTool.ProposalViewOf"/>, the card's one view rule): a typed change
/// or a file proposal, each with its stored value, whole. Anything else is <see cref="RecordFieldSets.FieldNotEditableReasonCode"/>
/// and nothing is written. Each ticked lookup needs the card's pick (<c>lookupPicks</c>): for a typed lookup it must be one of the staged
/// candidates, and EVERY pick (typed or file) is read again as the caller in the field's target table and must be readable and active
/// (<see cref="SearchRecordLookupTool.VerifyPickAsync"/>); a pick is never trusted on its own (task 042 notes, fix round 2).</para>
/// <para><b>The write is RecordUpdateService's (ADR-002, FR-12 a, FR-13).</b> <see cref="RecordUpdateService.ApplyAsync"/> with
/// <see cref="RecordUpdateConcurrency.CopilotVersioned"/> on the row version staged with the proposal: every update rule runs again (rights may
/// have changed since staging), and the one write is the caller's PATCH with <c>If-Match</c> on that version. A 412 is
/// <see cref="RecordUpdateService.RecordChangedReasonCode"/> ("The record changed; ask again."): nothing written, no file saved, the proposal
/// KEPT so Cancel can discard it. Any other refusal is its reason code with fixed words; nothing written, the proposal kept. This tool copies
/// no rule.</para>
/// <para><b>The file (FR-12, FR-11 Q6).</b> With staged files the card's answer is required (<c>saveFile</c>): absent is
/// <see cref="FileQuestionUnansweredReasonCode"/> and nothing is written. On <c>true</c>, after the fields are written (or with no fields: a
/// file-only save), each staged file is saved to the record through <see cref="StagedDocumentPersistService.SaveAsync"/> (task 022: SPE upload,
/// a <c>sprk_document</c> linked to the record, indexing and profile queued), one after the other, as the caller. A file that is not saved is a
/// warning; the field changes stand (FR-12 d). A started save always runs on <see cref="CancellationToken.None"/> (task 026's rule).</para>
/// <para><b>Once per proposal (FR-12 c).</b> <see cref="McpIdempotency"/> keyed by the DRAFT id (per caller), fail closed with a pending entry,
/// exactly as <c>spaarke_commit_record_create</c>: a proposal is saved at most once whatever <c>idempotencyKey</c> each press sends. The replay
/// runs BEFORE the proposal is read (it is deleted on success), so a retry of a finished Save answers the first result and writes nothing;
/// another payload after a save is <see cref="McpIdempotency.KeyReused"/>. A definite refusal keeps nothing, so a corrected call can save. A
/// write that threw (its outcome unknown) keeps <see cref="OutcomeUnknownReasonCode"/> and never writes again.</para>
/// <para><b>Discard (FR-11 c, FR-15 b), serialised with Save.</b> Deletes the caller's proposal and its staged files; nothing is written to
/// Dataverse or SPE. It runs through the SAME key as Save: while a Save holds it, discard is in progress and deletes nothing; after a Save it
/// answers <see cref="AlreadySavedReasonCode"/>; after a Save whose outcome is unknown it deletes the proposal and says it could not be confirmed;
/// a repeated discard is success.</para>
/// <para><b>Result (ADR-015, ADR-044).</b> <c>structuredContent</c> is <c>spaarke_get_record_card</c>'s shape for the record, read again as the
/// caller after the save, plus <c>warnings</c>. The <c>content</c> text names the changed fields' labels and the record's number only, never
/// a value. Logs carry the tool, outcome or reason code, latency, the changed-field count, file counts, the correlation id; never a value or a
/// file name (NFR-05).</para>
/// </remarks>
[McpArea(McpEndpoints.LegalOperationsArea)]
[Authorize]
internal sealed class SaveRecordChangesTool : McpToolDefinition
{
    internal const string ToolName = "spaarke_save_record_changes";

    internal const string DraftIdArgument = GetRecordDraftTool.DraftIdArgument;
    internal const string ActionArgument = "action";
    internal const string FieldsArgument = "fields";
    internal const string LookupPicksArgument = "lookupPicks";
    internal const string SaveFileArgument = "saveFile";
    internal const string IdempotencyKeyArgument = McpToolAuthorization.IdempotencyKeyArgument;

    internal const string SaveAction = "save";
    internal const string DiscardAction = "discard";

    /// <summary>The <c>reasonCode</c> of a Save sent without the answer to "Save this file to the record's documents?" while files are staged.</summary>
    internal const string FileQuestionUnansweredReasonCode = "record.file_question_unanswered";

    /// <summary>The <c>reasonCode</c> of a lookup pick that is missing, not one of the staged candidates, or no longer readable and active.</summary>
    internal const string LookupPickInvalidReasonCode = "record.lookup_pick_invalid";

    /// <summary>The <c>reasonCode</c> of a Save whose write threw (it may have happened): kept under the key, never written again.</summary>
    internal const string OutcomeUnknownReasonCode = "record.save_outcome_unknown";

    /// <summary>The <c>reasonCode</c> of a discard of a proposal that was already saved: nothing was deleted.</summary>
    internal const string AlreadySavedReasonCode = "record.already_saved";

    /// <summary>
    /// The <c>reasonCode</c> of a file-only Save (no field ticked) in which no file was saved: nothing was written, the key is freed and the
    /// proposal and its staged files are kept, so the user can press Save again or Cancel.
    /// </summary>
    internal const string FileNotSavedReasonCode = "record.file_not_saved";

    /// <summary>The <c>reasonCode</c> of a Save the caller ended before the write started: nothing was written, the proposal is kept.</summary>
    internal const string SaveCancelledReasonCode = "record.save_cancelled";

    /// <summary>
    /// The deadline of the write, on a token of its own (never the caller's: a caller who goes away must not strand a half-run save), as
    /// <c>spaarke_commit_record_create</c>'s. The write (<see cref="RecordUpdateService.ApplyAsync"/>) runs on it: when it passes, the write in
    /// flight is cancelled and answers <see cref="OutcomeUnknownReasonCode"/> (the PATCH may have landed; the key keeps it). It is checked before
    /// each file's save; a save that has started is never cancelled by it (cancelling the upload PUT after Graph committed the item would leave an
    /// SPE file with no document row). NFR-01's bound is 30 s, so 4 minutes only trips on a degraded dependency.
    /// </summary>
    internal static readonly TimeSpan SaveDeadline = TimeSpan.FromMinutes(4);

    /// <summary>
    /// How long a Save holds its key: <see cref="SaveDeadline"/>, then at most one file save that had already started (each call bounded only
    /// by its client's timeout: Dataverse 100 s, Graph 30 s), the proposal delete and the result's card read. As task 026's lock: 15 minutes
    /// is margin, not proof; a lapse leaves a pending entry that answers <see cref="OutcomeUnknownReasonCode"/> on retry, never a second write.
    /// </summary>
    internal static readonly TimeSpan SaveLockDuration = TimeSpan.FromMinutes(15);

    internal const string RetryResource = "mcp-save-record-changes";
    internal const string LockResource = "mcp-save-record-changes-lock";

    private static readonly McpIdempotencyScope SaveScope = new(ToolName, RetryResource, LockResource);

    private static readonly string[] Arguments =
        [DraftIdArgument, ActionArgument, FieldsArgument, LookupPicksArgument, SaveFileArgument, IdempotencyKeyArgument];

    /// <summary>The most field keys or picks one Save names (a field set has five editable fields).</summary>
    private const int MaxFields = 10;

    internal static McpToolError ProposalNotFound { get; } = new(
        RecordDraftStore.NotFoundReasonCode,
        "This change was not found for the signed-in user. It may have expired or already been saved. Ask Copilot to update the record again.",
        StatusCodes.Status404NotFound);

    internal static McpToolError ProposalUnavailable { get; } = new(
        RecordDraftStore.UnavailableReasonCode,
        "The change could not be read just now, so nothing was saved. Try again shortly.",
        StatusCodes.Status503ServiceUnavailable);

    /// <summary>A pick or the staged version could not be checked: <see cref="RecordToolSupport.Unavailable"/>'s code, in the save's words.</summary>
    internal static McpToolError CheckUnavailable { get; } = RecordToolSupport.Unavailable with
    {
        Message = "The changes could not be checked just now, so nothing was saved. Try again shortly.",
    };

    /// <summary>FR-12 a: the row changed after the proposal was staged (412). The card shows these words.</summary>
    internal static McpToolError RecordChanged { get; } = new(
        RecordUpdateService.RecordChangedReasonCode, "The record changed; ask again.", StatusCodes.Status409Conflict);

    /// <summary>
    /// A ticked change the card showed that Save could not check again: its lookup search failed now, or its row was dropped to fit the view
    /// (fix round 2, F4). <see cref="RecordToolSupport.UnavailableReasonCode"/>: nothing was written, the key is freed, the proposal is kept.
    /// </summary>
    internal static McpToolError ChangeNotChecked { get; } = new(
        RecordToolSupport.UnavailableReasonCode,
        "Spaarke could not check one of the ticked changes just now, so nothing was saved. Try again shortly.",
        StatusCodes.Status503ServiceUnavailable);

    internal static McpToolError FileQuestionUnanswered { get; } = new(
        FileQuestionUnansweredReasonCode,
        "Answer whether to save the attached file to the record's documents, then press Save again. Nothing was saved.",
        StatusCodes.Status400BadRequest);

    /// <summary>The caller went away before the write started: nothing was written and the proposal is kept.</summary>
    internal static McpToolError NotStarted { get; } = new(
        SaveCancelledReasonCode,
        "The request ended before the changes were saved, so nothing was saved. Press Save again.",
        StatusCodes.Status499ClientClosedRequest);

    internal const string Description =
        "Use for: the Spaarke record card only. It saves the changes the user ticked on a proposed update of a matter or project when "
        + "the user presses Save (action save, with the ticked fields, the lookup picks and the answer about the attached file), or "
        + "discards the proposal when the user cancels (action discard). Not for: the model; staging a change (use spaarke_update_record); "
        + "creating a record.";

    private static readonly JsonElement InputSchema = JsonSerializer.SerializeToElement(new JsonObject
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            [DraftIdArgument] = new JsonObject { ["type"] = "string", ["description"] = "The proposal's id (spaarke_update_record's draftId)." },
            [ActionArgument] = new JsonObject
            {
                ["type"] = "string",
                ["enum"] = new JsonArray(SaveAction, DiscardAction),
                ["description"] = "save (the default) writes the ticked changes; discard deletes the proposal and writes nothing.",
            },
            [FieldsArgument] = new JsonObject
            {
                ["type"] = "array",
                ["maxItems"] = MaxFields,
                ["items"] = new JsonObject { ["type"] = "string" },
                ["description"] = "save only: the field keys the user left ticked (may be empty for a file-only save).",
            },
            [LookupPicksArgument] = new JsonObject
            {
                ["type"] = "object",
                ["additionalProperties"] = new JsonObject { ["type"] = "string" },
                ["description"] = "save only: for each ticked lookup field, the id of the row the card shows or the user picked.",
            },
            [SaveFileArgument] = new JsonObject
            {
                ["type"] = "boolean",
                ["description"] = "save only, required when a file is attached: whether to save it to the record's documents.",
            },
            [IdempotencyKeyArgument] = new JsonObject
            {
                ["type"] = "string",
                ["maxLength"] = CreateRecordTool.IdempotencyKeyMaxLength,
                ["description"] = "The card's retry key for this press; a proposal is saved at most once whatever key is sent.",
            },
        },
        ["required"] = new JsonArray(DraftIdArgument, IdempotencyKeyArgument),
        ["additionalProperties"] = false,
    });

    public override McpServerTool Create(IServiceProvider services)
    {
        var tool = McpServerTool.Create(
            SaveAsync,
            new McpServerToolCreateOptions
            {
                Services = services,
                Name = ToolName,
                Title = "Save the changes to a matter or project",
                Description = Description,
                ReadOnly = false,
                Destructive = false,
                Idempotent = true,
                OpenWorld = false,
                // MCP Apps visibility: listed to the record card (app), never to the model.
                Meta = PlanAndLookupToolSupport.AppOnlyMeta(),
            });

        // The input schema is stated, not inferred; the handler reads the raw arguments against the same closed set.
        tool.ProtocolTool.InputSchema = InputSchema;
        return tool;
    }

    /// <summary>The handler the SDK binds: <see cref="RunAsync"/> inside the one per-call telemetry line (rows = the changed-field count).</summary>
    internal static Task<CallToolResult> SaveAsync(
        RequestContext<CallToolRequestParams> request,
        IHttpContextAccessor accessor,
        ITenantCache cache,
        RecordDraftStore drafts,
        RecordUpdateService updates,
        StagedDocumentPersistService persist,
        IDataverseUserClient user,
        IOptions<DataverseOptions> dataverse,
        TimeProvider time,
        ILogger<SaveRecordChangesTool> logger,
        CancellationToken cancellationToken)
    {
        var changed = 0;
        return DecisionToolCall.LogAroundAsync(
            logger, time, ToolName, accessor.HttpContext,
            () => RunAsync(
                request.Params?.Arguments, accessor.HttpContext, cache, drafts, updates, persist.SaveAsync, user,
                dataverse.Value.EnvironmentUrl, logger, cancellationToken, time: time, onSaved: count => changed = count),
            _ => changed);
    }

    /// <param name="save">The staged-file save (<see cref="StagedDocumentPersistService.SaveAsync"/> in production).</param>
    /// <param name="saveDeadline">The write's deadline (<see cref="SaveDeadline"/> by default; tests pass a short one).</param>
    /// <param name="time">The clock the deadline runs on (the host's; a test passes a fake one).</param>
    /// <param name="onSaved">Told the changed-field count of a save that wrote (for the telemetry line).</param>
    internal static async Task<CallToolResult> RunAsync(
        IDictionary<string, JsonElement>? arguments,
        HttpContext? http,
        ITenantCache cache,
        RecordDraftStore drafts,
        RecordUpdateService updates,
        Func<StagedDocumentSaveRequest, HttpContext, CancellationToken, Task<StagedDocumentSaveResult>> save,
        IDataverseUserClient user,
        string? environmentUrl,
        ILogger logger,
        CancellationToken cancellationToken,
        TimeSpan? saveDeadline = null,
        TimeProvider? time = null,
        Action<int>? onSaved = null)
    {
        // ADR-028 A10: no caller, nothing read. The proposal and the key are the caller's tid + oid.
        if (!PlanAndLookupToolSupport.HasCaller(http) || CreateRecordTool.OwnerOf(http!) is not { } owner)
        {
            return DocumentToolSupport.Failure(DocumentToolSupport.UserContextRequired, http);
        }

        var caller = http!;
        if (!TryReadArguments(arguments, caller, out var input, out var argumentError))
        {
            return argumentError!;
        }

        // A malformed id names no proposal: the same not-found as another caller's.
        if (input.DraftId is not { } draftGuid)
        {
            return DocumentToolSupport.Failure(ProposalNotFound, caller);
        }

        var context = new SaveContext(
            owner, draftGuid.ToString("N"), draftGuid.ToString("D"), caller, cache, drafts, updates, save, user, environmentUrl, logger);
        return input.Discard
            ? await DiscardAsync(context, cancellationToken)
            : await SaveOnceAsync(input, context, cancellationToken, saveDeadline ?? SaveDeadline, time ?? TimeProvider.System, onSaved);
    }

    /// <summary>What every step of one call needs.</summary>
    private sealed record SaveContext(
        RecordDraftOwner Owner, string DraftId, string WireId, HttpContext Http, ITenantCache Cache, RecordDraftStore Drafts,
        RecordUpdateService Updates, Func<StagedDocumentSaveRequest, HttpContext, CancellationToken, Task<StagedDocumentSaveResult>> Save,
        IDataverseUserClient User, string? EnvironmentUrl, ILogger Logger);

    // ---- save -------------------------------------------------------------------------------------------------------------------

    private static async Task<CallToolResult> SaveOnceAsync(
        SaveInput input, SaveContext context, CancellationToken cancellationToken, TimeSpan saveDeadline, TimeProvider time, Action<int>? onSaved)
    {
        // Keyed by the proposal (one save per proposal), with the proposal-wide fingerprint shared with discard; the payload a retry must
        // repeat is kept inside the entry (task 026's pattern). The replay runs before the proposal is read: a saved proposal is deleted.
        var fingerprint = DraftFingerprint(context.WireId);
        var payloadFingerprint = PayloadFingerprintOf(input);
        RetryEntry? replayed = null;
        var result = await McpIdempotency.RunOnceAsync<RetryEntry>(
            SaveScope, context.Cache, context.Http, context.WireId, fingerprint,
            replay: earlier =>
            {
                // Discarded (or a discard cut off): the proposal is gone, as for any Save after a Cancel.
                if (earlier.Discarded)
                {
                    return DocumentToolSupport.Failure(ProposalNotFound, context.Http);
                }

                // A pending entry whose writer is gone, or a write that threw: it may have been written, so never write again.
                if (earlier.IsPending || earlier.OutcomeUnknown || earlier.RecordId is null || RecordFieldSets.Get(earlier.RecordType) is null)
                {
                    return DocumentToolSupport.Failure(OutcomeUnknownError(earlier.RecordType), context.Http);
                }

                if (!string.Equals(earlier.PayloadFingerprint, payloadFingerprint, StringComparison.Ordinal))
                {
                    return DocumentToolSupport.Failure(McpIdempotency.KeyReused, context.Http); // reworded by InSaveWords
                }

                replayed = earlier;
                return DocumentToolSupport.Failure(ProposalUnavailable, context.Http); // not returned: replaced below by the card read again
            },
            run: () => SaveProposalAsync(input, context, fingerprint, payloadFingerprint, cancellationToken, saveDeadline, time, onSaved),
            context.Logger, cancellationToken, failClosed: true, lockDuration: SaveLockDuration,
            pendingEntry: () => RetryEntry.PendingOf(fingerprint));

        if (replayed is { RecordId: { } id } entry)
        {
            // A replay writes nothing: the telemetry line reports 0 rows (the first call reported its changes).
            onSaved?.Invoke(0);
            var set = RecordFieldSets.Get(entry.RecordType)!;
            return await ResultOfAsync(set, Guid.Parse(id), entry.ChangedFields, entry.FilesSaved, entry.Warnings, entry.Notices ?? [], context, replay: true);
        }

        return InSaveWords(result, context.Http);
    }

    /// <summary>The retry key's own answers in the Save's words: the key is the proposal, so "use a new idempotencyKey" could never help.</summary>
    private static CallToolResult InSaveWords(CallToolResult result, HttpContext http) =>
        DecisionToolCall.OutcomeOf(result) switch
        {
            McpIdempotency.KeyReusedReasonCode => DocumentToolSupport.Failure(McpIdempotency.KeyReused with
            {
                Message = "This change was already saved with other choices, so nothing new was saved. Check the record in Spaarke, or ask Copilot to update it again.",
            }, http),
            McpIdempotency.KeyInProgressReasonCode => DocumentToolSupport.Failure(McpIdempotency.KeyInProgress with
            {
                Message = "This change is already being saved or discarded, so nothing new was started. Wait a moment, then press Save again.",
            }, http),
            McpIdempotency.UnavailableReasonCode => DocumentToolSupport.Failure(McpIdempotency.Unavailable with
            {
                Message = "The change could not be checked just now, so nothing was saved. Try again shortly.",
            }, http),
            _ => result,
        };

    /// <summary>The one save: the caller's proposal, the checks, RecordUpdateService's versioned write, the file saves, the delete.</summary>
    private static async Task<(CallToolResult Result, RetryEntry? Kept)> SaveProposalAsync(
        SaveInput input, SaveContext context, string fingerprint, string payloadFingerprint, CancellationToken cancellationToken,
        TimeSpan saveDeadline, TimeProvider time, Action<int>? onSaved)
    {
        var http = context.Http;

        // FR-15 d: the caller's own proposal, read again under tid + oid + id. Not cancelled with the caller (a throw here would leave the
        // pending entry, so the proposal would answer "outcome unknown" although nothing was asked of the service).
        var read = await context.Drafts.GetAsync(context.Owner, context.DraftId, CancellationToken.None);
        if (read.Outcome == RecordDraftOutcome.Unavailable)
        {
            return (DocumentToolSupport.Failure(ProposalUnavailable, http), null);
        }

        if (read.Value is not { Kind: RecordDraftKind.Update, Proposal: { } proposal } draft
            || RecordFieldSets.Get(draft.RecordType) is not { } set
            || !Guid.TryParse(proposal.RecordId, out var recordId))
        {
            return (DocumentToolSupport.Failure(ProposalNotFound, http), null);
        }

        // FR-11 Q6: with a file staged, the card's answer is required; without one there is nothing to answer.
        if (draft.Files.Count > 0 && input.SaveFile is null)
        {
            return (DocumentToolSupport.Failure(FileQuestionUnanswered, http), null);
        }

        if (draft.Files.Count == 0 && input.SaveFile == true)
        {
            return (DocumentToolSupport.InvalidArgument($"No file is attached to this change, so '{SaveFileArgument}' cannot be true. Nothing was saved.", http), null);
        }

        var saveFiles = input.SaveFile == true;
        if (input.Fields.Count == 0 && !saveFiles)
        {
            return (DocumentToolSupport.InvalidArgument($"Nothing is ticked: send at least one field in '{FieldsArgument}', or '{SaveFileArgument}' true. Nothing was saved.", http), null);
        }

        // The rows the card was shown, as the card's read built them: the file-proposed lookups resolved NOW as the caller (the same search the
        // read runs; a lookup it cannot resolve is absent, so it cannot be saved), and the whole view fitted to 64 KiB (file plain rows that
        // did not fit are absent). A pick for a file lookup must be one of these candidates (not cancelled with the caller, as the reads above).
        var notChecked = new HashSet<string>(StringComparer.Ordinal);
        var fileLookups = await GetRecordDraftTool.ResolveFileLookupsAsync(set, proposal, context.User, context.Logger, CancellationToken.None, notChecked);
        var fitted = GetRecordDraftTool.FitBodyOf(draft, fileLookups);
        if (!fitted.Fits || fitted.Body.Proposal is not { } view)
        {
            return (DocumentToolSupport.Failure(GetRecordDraftTool.ProposalTooLargeToShow, http), null);
        }

        // A row the card could have shown but that is absent now (its search failed, or it was dropped to fit) is "could not check", not "never proposed".
        notChecked.UnionWith(fitted.Dropped);
        var selected = SelectChanges(set, proposal, view, input, notChecked);
        if (selected.Error is { } selectionError)
        {
            return (DocumentToolSupport.Failure(selectionError, http), null);
        }

        // Every picked row is read again AS THE CALLER (never trusted from the card or the 4 h proposal). Not cancelled with the caller, as
        // the proposal read above. Nothing is written for any answer but Verified.
        foreach (var (field, pick) in selected.Picks)
        {
            var check = await SearchRecordLookupTool.VerifyPickAsync(context.User, set, field, pick, context.Logger, CancellationToken.None);
            if (check != SearchRecordLookupTool.PickCheck.Verified)
            {
                context.Logger.LogWarning(
                    "MCP tool {ToolName}: a lookup pick was not verified ({Check}, field {FieldKey}); nothing was saved. CorrelationId={CorrelationId}",
                    ToolName, check, field.Key, http.TraceIdentifier);
                return (DocumentToolSupport.Failure(check switch
                {
                    SearchRecordLookupTool.PickCheck.NotAvailable => PickNoLongerAvailable(field),
                    SearchRecordLookupTool.PickCheck.UserContextRequired => DocumentToolSupport.UserContextRequired,
                    _ => CheckUnavailable,
                }, http), null);
            }
        }

        // The caller went away before the write: nothing was asked of the service, so nothing is kept.
        if (cancellationToken.IsCancellationRequested)
        {
            return (DocumentToolSupport.Failure(NotStarted, http), null);
        }

        // The write and the file saves run on the save's own deadline, not the caller's token (task 026's rule).
        using var deadlineSource = new CancellationTokenSource(saveDeadline, time);
        var deadline = deadlineSource.Token;
        var warnings = new List<string>();
        var notices = new List<string>();
        var changedKeys = selected.Changes.Select(c => c.Field).ToList();

        if (selected.Changes.Count > 0)
        {
            if (!long.TryParse(proposal.RowVersion, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var version))
            {
                // 042 never stages without a row version; a proposal without one cannot be saved conditionally, so nothing is written.
                return (DocumentToolSupport.Failure(CheckUnavailable, http), null);
            }

            RecordUpdateOutcome outcome;
            var updateCorrelationId = Guid.NewGuid();
            context.Logger.LogInformation(
                "MCP tool {ToolName}: the {RecordType} save starts as update {UpdateCorrelationId}. CorrelationId={CorrelationId}",
                ToolName, set.RecordType, updateCorrelationId, http.TraceIdentifier);
            try
            {
                // ADR-002 / FR-13: the one owner of the update rules, in versioned mode. The table comes only from RecordFieldSets.
                outcome = await context.Updates.ApplyAsync(
                    new RecordUpdateRequest(
                        set.Table, recordId, UpdateRecordTool.ItemOf(set, selected.Changes, selected.Choices), context.Owner.Oid, updateCorrelationId),
                    RecordUpdateConcurrency.CopilotVersioned(version),
                    deadline);
            }
            catch (Exception ex)
            {
                // The service threw: the PATCH may have landed. Kept under the key, so a retry never writes again; the proposal is kept.
                context.Logger.LogError(
                    "MCP tool {ToolName}: the {RecordType} save faulted ({ExceptionType}, deadline passed: {DeadlinePassed}); outcome unknown. CorrelationId={CorrelationId}",
                    ToolName, set.RecordType, ex.GetType().Name, deadline.IsCancellationRequested, http.TraceIdentifier);
                return (DocumentToolSupport.Failure(OutcomeUnknownError(set.RecordType), http), RetryEntry.UnknownOf(fingerprint, set.RecordType));
            }

            if (outcome.OutcomeUnknown)
            {
                // The PATCH's answer was lost: it may have landed. As a throw: kept under the key, never written again; the proposal is kept.
                context.Logger.LogError(
                    "MCP tool {ToolName}: the {RecordType} save got no usable answer ({ReasonCode}); outcome unknown. CorrelationId={CorrelationId}",
                    ToolName, set.RecordType, outcome.ReasonCode, http.TraceIdentifier);
                return (DocumentToolSupport.Failure(OutcomeUnknownError(set.RecordType), http), RetryEntry.UnknownOf(fingerprint, set.RecordType));
            }

            if (outcome.Kind == RecordUpdateOutcomeKind.Refused && !outcome.Wrote)
            {
                context.Logger.LogWarning(
                    "MCP tool {ToolName}: the {RecordType} save was refused ({ReasonCode}); nothing was written and the proposal is kept. CorrelationId={CorrelationId}",
                    ToolName, set.RecordType, outcome.ReasonCode, http.TraceIdentifier);
                return (DocumentToolSupport.Failure(RefusalOf(set, outcome.ReasonCode), http), null);
            }

            if (outcome.Wrote)
            {
                // Written, with a step after the write unfinished (unreachable for the matter and project field sets today): the changes stand.
                context.Logger.LogWarning(
                    "MCP tool {ToolName}: the {RecordType} changes were written but a later step was refused ({ReasonCode}). CorrelationId={CorrelationId}",
                    ToolName, set.RecordType, outcome.ReasonCode, http.TraceIdentifier);
                notices.Add($"The changes were saved, but Spaarke could not finish every step after the save. Check the {set.RecordType} in Spaarke.");
            }
        }

        // From here the changes are written: the file follows them and the proposal goes, whatever the caller does now.
        onSaved?.Invoke(changedKeys.Count);
        var (filesSaved, firstFailure) = saveFiles ? await SaveFilesAsync(draft, set, recordId, context, warnings, notices, deadline) : (0, null);

        // A file-only Save (nothing ticked) that saved no file did nothing at all: an error, not a success with a warning. The key is freed and
        // the proposal and its staged files are kept, so the card can offer Save again or Cancel.
        if (selected.Changes.Count == 0 && saveFiles && filesSaved == 0)
        {
            return (DocumentToolSupport.Failure(
                new McpToolError(FileNotSavedReasonCode, firstFailure ?? $"The file was not saved. Add it from the {set.RecordType} record.", StatusCodes.Status502BadGateway), http), null);
        }

        var deleted = await context.Drafts.DeleteAsync(context.Owner, context.DraftId, CancellationToken.None);
        if (!deleted.IsOk)
        {
            context.Logger.LogWarning(
                "MCP tool {ToolName}: the saved proposal was not deleted ({Outcome}); it lapses in 4 hours. CorrelationId={CorrelationId}",
                ToolName, deleted.Outcome, http.TraceIdentifier);
        }

        context.Logger.LogInformation(
            "MCP tool {ToolName}: saved a {RecordType}; {FieldCount} fields changed; {FileCount} files, file saved: {FileSaved} ({SavedCount} saved, {Bytes} bytes); {WarningCount} warnings. CorrelationId={CorrelationId}",
            ToolName, set.RecordType, changedKeys.Count, draft.Files.Count, filesSaved > 0, filesSaved,
            saveFiles ? draft.Files.Sum(f => f.SizeBytes) : 0, warnings.Count, http.TraceIdentifier);

        var result = await ResultOfAsync(set, recordId, changedKeys, filesSaved, warnings, notices, context, replay: false);
        return (result, new RetryEntry(
            fingerprint, set.RecordType, recordId.ToString("D"), changedKeys, filesSaved, warnings, OutcomeUnknown: false, IsPending: false,
            PayloadFingerprint: payloadFingerprint, Notices: notices));
    }

    /// <summary>What a Save writes: the changes (field key, value) in field-set order, the lookup choices carrying the picks, the picks to verify.</summary>
    private sealed record Selection(
        IReadOnlyList<RecordDraftChange> Changes, IReadOnlyList<RecordLookupChoice> Choices, IReadOnlyList<(RecordField Field, Guid Pick)> Picks,
        McpToolError? Error);

    /// <summary>
    /// The changes to write, from the stored proposal and the card's ticks only (pure). The rows the card was shown are
    /// <paramref name="view"/> (the one rule, <see cref="GetRecordDraftTool.FitBodyOf"/>: a typed change, or a file proposal for an editable field
    /// the user did not type and that differs from the current value, whose lookup resolved as the caller and whose plain value fit). A ticked
    /// field outside that view, or not an editable field, is <see cref="RecordFieldSets.FieldNotEditableReasonCode"/>. Values: the row's value
    /// as the card shows it, WHOLE (typed or file: the view never clips a value that can be written); a lookup's card pick, which must be one of
    /// the candidates the row shows (a "no match" row has none, so it cannot be saved). A ticked field that is absent only because it could not be
    /// checked just now (<paramref name="notChecked"/>: a file lookup whose search failed, a file row dropped to fit) is <see cref="ChangeNotChecked"/>,
    /// not "not among the proposed changes". Pure.
    /// </summary>
    private static Selection SelectChanges(
        RecordFieldSet set, RecordUpdateProposal proposal, GetRecordDraftTool.ProposalView view, SaveInput input, IReadOnlySet<string> notChecked)
    {
        static Selection Refuse(McpToolError error) => new([], [], [], error);

        var typed = view.Changes.ToDictionary(c => c.Field, StringComparer.Ordinal);
        var fromFiles = view.FileProposals.GroupBy(c => c.Field, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        var ticked = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in input.Fields)
        {
            var field = set.EditableFields.FirstOrDefault(f => string.Equals(f.Key, name, StringComparison.OrdinalIgnoreCase));
            if (field is null || !(typed.ContainsKey(field.Key) || fromFiles.ContainsKey(field.Key)))
            {
                return Refuse(field is not null && notChecked.Contains(field.Key) ? ChangeNotChecked : NotInTheProposal(set));
            }

            if (!ticked.Add(field.Key))
            {
                return Refuse(new McpToolError(
                    DocumentToolSupport.InvalidArgumentReasonCode, $"'{FieldsArgument}' names the {field.Label} field twice. Nothing was saved.", StatusCodes.Status400BadRequest));
            }
        }

        // A pick for a field that is not a ticked lookup is not part of this Save.
        foreach (var pickField in input.LookupPicks.Keys)
        {
            if (set.EditableFields.FirstOrDefault(f => string.Equals(f.Key, pickField, StringComparison.OrdinalIgnoreCase)) is not { Lookup: not null } picked
                || !ticked.Contains(picked.Key))
            {
                return Refuse(new McpToolError(
                    DocumentToolSupport.InvalidArgumentReasonCode,
                    $"'{LookupPicksArgument}' may name only the ticked lookup fields. Nothing was saved.",
                    StatusCodes.Status400BadRequest));
            }
        }

        var changes = new List<RecordDraftChange>();
        var choices = new List<RecordLookupChoice>();
        var picks = new List<(RecordField, Guid)>();
        foreach (var field in set.EditableFields.Where(f => ticked.Contains(f.Key)))
        {
            var isTyped = typed.ContainsKey(field.Key);
            if (field.Lookup is null)
            {
                // The value the card shows, whole (the view never clips a plain value that can be written).
                var value = (isTyped ? typed[field.Key] : fromFiles[field.Key]).NewValue;
                if (string.IsNullOrEmpty(value))
                {
                    return Refuse(NotInTheProposal(set));
                }

                changes.Add(new RecordDraftChange(field.Key, null, value, isTyped ? RecordChangeSource.Typed : RecordChangeSource.File));
                continue;
            }

            // The picks are keyed case-insensitively (TryReadArguments).
            if (!input.LookupPicks.TryGetValue(field.Key, out var id))
            {
                return Refuse(PickMissing(field));
            }

            // The pick is one of the candidates the card was shown for the field: the staged ones for a typed lookup (FR-11 b), the ones the
            // caller's own search resolves now for a file lookup. The caller read below then checks the row itself.
            if (!((isTyped ? typed[field.Key] : fromFiles[field.Key]).Candidates?
                    .Any(c => Guid.TryParse(c.Id, out var candidate) && candidate == id) ?? false))
            {
                return Refuse(PickNotOffered(field));
            }

            changes.Add(new RecordDraftChange(field.Key, null, null, isTyped ? RecordChangeSource.Typed : RecordChangeSource.File));
            choices.Add(new RecordLookupChoice(field.Key, [], id.ToString("D")));
            picks.Add((field, id));
        }

        return new Selection(changes, choices, picks, null);
    }

    private static McpToolError NotInTheProposal(RecordFieldSet set) => new(
        RecordFieldSets.FieldNotEditableReasonCode,
        $"One of the ticked fields is not among the proposed changes, so nothing was saved. The fields of a {set.RecordType} that can be changed here are {string.Join(", ", set.EditableLabels)}.",
        StatusCodes.Status400BadRequest);

    private static McpToolError PickMissing(RecordField field) => new(
        LookupPickInvalidReasonCode, $"Pick a value for {field.Label}, then press Save again. Nothing was saved.", StatusCodes.Status400BadRequest);

    private static McpToolError PickNotOffered(RecordField field) => new(
        LookupPickInvalidReasonCode, $"The value picked for {field.Label} is not one of the choices offered, so nothing was saved. Ask Copilot again.", StatusCodes.Status400BadRequest);

    private static McpToolError PickNoLongerAvailable(RecordField field) => new(
        LookupPickInvalidReasonCode,
        $"The value picked for {field.Label} is no longer available to you, so nothing was saved. Ask Copilot again.",
        StatusCodes.Status409Conflict);

    /// <summary>
    /// RecordUpdateService's refusal as the card shows it: its reason code with fixed, user-facing words (the service's words are the chat
    /// tool's: they carry the code and may say "from chat"). <c>record.changed</c> is the FR-12 a text. Nothing was written.
    /// </summary>
    private static McpToolError RefusalOf(RecordFieldSet set, string? reasonCode) =>
        reasonCode switch
        {
            RecordUpdateService.RecordChangedReasonCode => RecordChanged,
            DataverseUserClientErrorCodes.AccessDenied => new McpToolError(
                reasonCode, $"You do not have permission to change this {set.RecordType}, so nothing was saved.", StatusCodes.Status403Forbidden),
            DataverseUserClientErrorCodes.UserContextRequired => DocumentToolSupport.UserContextRequired,
            _ => new McpToolError(
                reasonCode ?? DataverseUserClientErrorCodes.ServiceError,
                $"Spaarke could not save these changes to the {set.RecordType}, so nothing was saved. Check the {set.RecordType} in Spaarke, or ask Copilot again.",
                StatusCodes.Status409Conflict),
        };

    /// <summary>
    /// Saves each staged file to the record, one after the other (FR-12 d), as task 026 saves a new record's files: a file that cannot be read
    /// from the proposal or is not saved adds a warning naming its position (never its name or a code: the code goes to the log); a file saved
    /// whose indexing could not be queued adds a notice; a started save is never cancelled. Returns how many were saved and the words of the
    /// first file that was not (null when every file was saved).
    /// </summary>
    private static async Task<(int Saved, string? FirstFailure)> SaveFilesAsync(
        RecordDraft draft, RecordFieldSet set, Guid recordId, SaveContext context, List<string> warnings, List<string> notices, CancellationToken deadline)
    {
        var saved = 0;
        string? firstFailure = null;
        void NotSaved(string words)
        {
            warnings.Add(words);
            firstFailure ??= words;
        }

        for (var i = 0; i < draft.Files.Count; i++)
        {
            var position = $"File {i + 1} of {draft.Files.Count}";
            if (deadline.IsCancellationRequested)
            {
                NotSaved($"{position} was not saved because saving the changes took too long. Add it from the {set.RecordType} record.");
                continue;
            }

            var content = await context.Drafts.GetFileAsync(context.Owner, draft.DraftId, draft.Files[i].FileId, CancellationToken.None);
            if (!content.IsOk || content.Value is not { } file)
            {
                context.Logger.LogWarning(
                    "MCP tool {ToolName}: staged file {Index} could not be read ({Outcome}). CorrelationId={CorrelationId}",
                    ToolName, i + 1, content.Outcome, context.Http.TraceIdentifier);
                NotSaved($"{position} could not be read from the proposal, so it was not saved. Add it from the {set.RecordType} record.");
                continue;
            }

            StagedDocumentSaveResult outcome;
            try
            {
                // Run to a defined outcome, not on the deadline (task 026 fix round 3): each call is bounded by its client's timeout.
                outcome = await context.Save(
                    new StagedDocumentSaveRequest(
                        context.Owner.TenantId, context.Owner.Oid, set.Table, recordId, file.File.Name, file.Content, context.Http.TraceIdentifier),
                    context.Http, CancellationToken.None);
            }
            catch (Exception ex)
            {
                context.Logger.LogError(
                    "MCP tool {ToolName}: staged file {Index} save faulted ({ExceptionType}). CorrelationId={CorrelationId}",
                    ToolName, i + 1, ex.GetType().Name, context.Http.TraceIdentifier);
                outcome = new StagedDocumentSaveResult(null, StagedDocumentSaveCodes.UploadFailed);
            }

            if (outcome.Saved)
            {
                saved++;
                if (outcome.WarningCode is { } queued)
                {
                    context.Logger.LogWarning(
                        "MCP tool {ToolName}: staged file {Index} was saved but not queued ({Code}). CorrelationId={CorrelationId}",
                        ToolName, i + 1, queued, context.Http.TraceIdentifier);
                    notices.Add($"{position} was saved, but searching and summarising it will be delayed.");
                }

                continue;
            }

            context.Logger.LogWarning(
                "MCP tool {ToolName}: staged file {Index} was not saved ({Code}). CorrelationId={CorrelationId}",
                ToolName, i + 1, outcome.WarningCode ?? StagedDocumentSaveCodes.UploadFailed, context.Http.TraceIdentifier);
            NotSaved($"{position} was not saved. Add it from the {set.RecordType} record.");
        }

        return (saved, firstFailure);
    }

    /// <summary>
    /// The card's result: <c>spaarke_get_record_card</c>'s shape for the record, read again as the caller (no fields when that read fails or
    /// would not fit: <c>fields</c> is then OMITTED, not empty; the write stands and the card reads it itself), plus the warnings (one line per
    /// file not saved) and the optional notices. The text names the changed fields' labels and the record's number only.
    /// </summary>
    private static async Task<CallToolResult> ResultOfAsync(
        RecordFieldSet set, Guid recordId, IReadOnlyList<string> changedKeys, int filesSaved, IReadOnlyList<string> warnings, IReadOnlyList<string> notices,
        SaveContext context, bool replay)
    {
        var card = await RecordToolSupport.ReadCardAsync(context.User, set, recordId, keys: null, context.Logger, CancellationToken.None);
        var read = card.Outcome == RecordToolSupport.CardReadOutcome.Read;
        var number = read ? card.Fields.FirstOrDefault(f => f.Key == "number")?.Value : null;
        var link = RecordToolSupport.OpenLink(context.EnvironmentUrl, set, recordId);
        var result = ResultOf(set, recordId, number, read ? card.RowVersion : null, link, read ? card.Fields : null, changedKeys, filesSaved, warnings, notices, replay);
        return RecordToolSupport.WireBytes(result) < RecordToolSupport.ResultLimitBytes
            ? result
            : ResultOf(set, recordId, number, null, link, null, changedKeys, filesSaved, warnings, notices, replay);
    }

    /// <summary>The result, pure: the text names the record type, its number, the changed fields' labels and counts; values only in <c>structuredContent</c>.</summary>
    internal static CallToolResult ResultOf(
        RecordFieldSet set, Guid recordId, string? number, string? rowVersion, string? consoleLink, IReadOnlyList<RecordToolSupport.CardField>? fields,
        IReadOnlyList<string> changedKeys, int filesSaved, IReadOnlyList<string> warnings, IReadOnlyList<string> notices, bool replay)
    {
        var record = string.IsNullOrWhiteSpace(number) ? $"the {set.RecordType}" : $"{set.RecordType} {McpText.SingleLine(number)}";
        var labels = string.Join(", ", changedKeys.Select(k => set.EditableFields.FirstOrDefault(f => f.Key == k)?.Label ?? k));
        var text = (changedKeys.Count > 0 ? $"Saved the changes to {record}: {labels}." : $"Saved to {record}.")
                   + (filesSaved == 0 ? string.Empty : $" {filesSaved} file{(filesSaved == 1 ? " was" : "s were")} saved to its documents.")
                   + (warnings.Count == 0 ? string.Empty : $" {warnings.Count} warning{(warnings.Count == 1 ? string.Empty : "s")}.")
                   + (replay ? " These changes were already saved; nothing new was saved." : string.Empty);
        return DecisionToolCall.Success(text, new SaveBody(set.RecordType, recordId.ToString("D"), rowVersion, consoleLink, fields, warnings, notices.Count == 0 ? null : notices));
    }

    internal static McpToolError OutcomeUnknownError(string recordType)
    {
        // A pending entry does not know its record type.
        recordType = string.IsNullOrWhiteSpace(recordType) ? "record" : recordType;
        return new(
            OutcomeUnknownReasonCode,
            $"Spaarke could not confirm whether the changes to the {recordType} were saved, and this change cannot be saved again. Check the {recordType} in Spaarke; to change it, ask Copilot again.",
            StatusCodes.Status500InternalServerError);
    }

    // ---- discard (FR-11 c, FR-15 b) ---------------------------------------------------------------------------------------------

    /// <summary>
    /// Discard through the SAVE's key (the proposal id, per caller), so it never overlaps a Save: while a Save holds the key discard is refused
    /// and deletes nothing; what the Save left in the entry (a saved record, an unknown outcome, a discard) decides the answer. A repeated
    /// discard replays success (task 026's pattern).
    /// </summary>
    private static async Task<CallToolResult> DiscardAsync(SaveContext context, CancellationToken cancellationToken)
    {
        var fingerprint = DraftFingerprint(context.WireId);
        RetryEntry? earlierEntry = null;
        var result = await McpIdempotency.RunOnceAsync<RetryEntry>(
            SaveScope, context.Cache, context.Http, context.WireId, fingerprint,
            replay: earlier =>
            {
                earlierEntry = earlier;
                return DocumentToolSupport.Failure(ProposalUnavailable, context.Http); // not returned: answered below
            },
            run: async () =>
            {
                var (outcome, deleted) = await DeleteProposalAsync(context);
                return (outcome, deleted ? RetryEntry.DiscardedOf(fingerprint) : null);
            },
            context.Logger, cancellationToken, failClosed: true,
            pendingEntry: () => RetryEntry.PendingDiscardOf(fingerprint));

        if (earlierEntry is { } entry)
        {
            return await DiscardAfterEarlierAsync(entry, context);
        }

        return InDiscardWords(result, context.Http);
    }

    /// <summary>What a discard answers when the key already holds an entry (the Save's, or an earlier discard's).</summary>
    private static async Task<CallToolResult> DiscardAfterEarlierAsync(RetryEntry entry, SaveContext context)
    {
        // An earlier discard: success again. A discard cut off before it recorded (its entry still pending): finish it; a proposal already
        // gone is the discard's goal.
        if (entry.Discarded)
        {
            if (!entry.IsPending)
            {
                return DiscardedResult(context.WireId);
            }

            var (finished, _) = await DeleteProposalAsync(context);
            return DecisionToolCall.OutcomeOf(finished) == ProposalNotFound.ReasonCode ? DiscardedResult(context.WireId) : finished;
        }

        // The Save wrote: nothing to discard (the proposal was deleted, or lapses by itself).
        if (entry is { RecordId: not null, OutcomeUnknown: false, IsPending: false } && RecordFieldSets.Get(entry.RecordType) is { } set)
        {
            return DocumentToolSupport.Failure(
                new McpToolError(
                    AlreadySavedReasonCode,
                    $"These changes were already saved to the {set.RecordType}, so nothing was discarded. Open it in Spaarke to check.",
                    StatusCodes.Status409Conflict),
                context.Http);
        }

        // A Save whose outcome is unknown (the service threw, or its writer is gone with the entry still pending): the changes may have been
        // written. The proposal can never be saved again, so it is deleted; the answer says the outcome could not be confirmed.
        var (deleteResult, deleted) = await DeleteProposalAsync(context);
        if (!deleted)
        {
            return deleteResult;
        }

        var recordType = string.IsNullOrWhiteSpace(entry.RecordType) ? "record" : entry.RecordType;
        return DocumentToolSupport.Failure(
            new McpToolError(
                OutcomeUnknownReasonCode,
                $"The change was discarded, but Spaarke could not confirm whether it had already been saved. Check the {recordType} in Spaarke.",
                StatusCodes.Status500InternalServerError),
            context.Http);
    }

    /// <summary>
    /// Reads the caller's proposal (an expired one is not found by its own end of life) and deletes it with its files. <c>Deleted</c> is true when
    /// it was there and is gone. Not cancelled with the caller: once the key's entry is pending, a half-run discard would strand it.
    /// </summary>
    private static async Task<(CallToolResult Result, bool Deleted)> DeleteProposalAsync(SaveContext context)
    {
        var unavailable = ProposalUnavailable with { Message = "The change could not be discarded just now. Try again shortly." };
        var current = await context.Drafts.GetAsync(context.Owner, context.DraftId, CancellationToken.None);
        if (current.Outcome == RecordDraftOutcome.Unavailable)
        {
            return (DocumentToolSupport.Failure(unavailable, context.Http), false);
        }

        if (current.Value is not { Kind: RecordDraftKind.Update })
        {
            return (DocumentToolSupport.Failure(ProposalNotFound, context.Http), false);
        }

        var deleted = await context.Drafts.DeleteAsync(context.Owner, context.DraftId, CancellationToken.None);
        if (deleted.Outcome == RecordDraftOutcome.Unavailable)
        {
            return (DocumentToolSupport.Failure(unavailable, context.Http), false);
        }

        if (!deleted.IsOk)
        {
            return (DocumentToolSupport.Failure(ProposalNotFound, context.Http), false);
        }

        context.Logger.LogInformation("MCP tool {ToolName}: discarded a proposal. CorrelationId={CorrelationId}", ToolName, context.Http.TraceIdentifier);
        return (DiscardedResult(context.WireId), true);
    }

    private static CallToolResult InDiscardWords(CallToolResult result, HttpContext http) =>
        DecisionToolCall.OutcomeOf(result) switch
        {
            McpIdempotency.KeyInProgressReasonCode => DocumentToolSupport.Failure(McpIdempotency.KeyInProgress with
            {
                Message = "This change is being saved or discarded, so nothing was discarded. Wait a moment, then check the record in Spaarke.",
            }, http),
            McpIdempotency.UnavailableReasonCode => DocumentToolSupport.Failure(McpIdempotency.Unavailable with
            {
                Message = "The change could not be checked just now, so nothing was discarded. Try again shortly.",
            }, http),
            _ => result,
        };

    private static CallToolResult DiscardedResult(string wireId) =>
        DecisionToolCall.Success("The proposed change was discarded; nothing was saved.", new DiscardBody(wireId, Discarded: true));

    /// <summary>The one fingerprint every call on a proposal carries (save and discard alike); the entry's kind decides each answer.</summary>
    internal static string DraftFingerprint(string wireId) => McpIdempotency.FingerprintOf("record-update-proposal", wireId);

    /// <summary>What a retry of a Save must repeat: the ticked field keys, the picks and the file answer, in a fixed order (never a value).</summary>
    internal static string PayloadFingerprintOf(SaveInput input) =>
        McpIdempotency.FingerprintOf(
            string.Join(',', input.Fields.Select(f => f.ToLowerInvariant()).Order(StringComparer.Ordinal)),
            string.Join(',', input.LookupPicks.Select(p => $"{p.Key.ToLowerInvariant()}={p.Value:D}").Order(StringComparer.Ordinal)),
            input.SaveFile switch { true => "file:yes", false => "file:no", null => "file:-" });

    // ---- arguments --------------------------------------------------------------------------------------------------------------

    /// <param name="DraftId">The proposal id, or null when it is not a GUID (not found).</param>
    /// <param name="Discard">action = discard.</param>
    /// <param name="Fields">save: the ticked field keys as sent (trimmed).</param>
    /// <param name="LookupPicks">save: the picked row id per lookup field key as sent.</param>
    /// <param name="SaveFile">save: the file answer, or null when not sent.</param>
    /// <param name="IdempotencyKey">The card's retry key for the press (a proposal is saved once whatever key is sent).</param>
    internal sealed record SaveInput(
        Guid? DraftId, bool Discard, IReadOnlyList<string> Fields, IReadOnlyDictionary<string, Guid> LookupPicks, bool? SaveFile, string IdempotencyKey);

    /// <summary>
    /// The closed argument set: <c>draftId</c> and <c>idempotencyKey</c> (text, required); <c>action</c> <c>save</c> (default) or <c>discard</c>;
    /// save takes <c>fields</c> (required array of text), <c>lookupPicks</c> (object of field key to row id) and <c>saveFile</c> (boolean);
    /// discard takes none of them. Anything else is refused with the fix; messages name arguments, never a value.
    /// </summary>
    internal static bool TryReadArguments(IDictionary<string, JsonElement>? arguments, HttpContext? http, out SaveInput input, out CallToolResult? error)
    {
        input = null!;
        error = null;
        var fix = $"{ToolName} takes {DraftIdArgument} and {IdempotencyKeyArgument} (text) and {ActionArgument} ({SaveAction} or {DiscardAction}; "
                  + $"{SaveAction} by default); {SaveAction} also takes {FieldsArgument} (an array of field keys), {LookupPicksArgument} (an object of "
                  + $"field key to row id) and {SaveFileArgument} (true or false).";
        if (arguments is null || arguments.Keys.Any(k => !Arguments.Contains(k, StringComparer.Ordinal))
            || !arguments.TryGetValue(DraftIdArgument, out var idElement) || idElement.ValueKind != JsonValueKind.String
            || !arguments.TryGetValue(IdempotencyKeyArgument, out var keyElement) || keyElement.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(keyElement.GetString()))
        {
            error = DocumentToolSupport.InvalidArgument(fix, http);
            return false;
        }

        var key = keyElement.GetString()!.Trim();
        if (key.Length > CreateRecordTool.IdempotencyKeyMaxLength)
        {
            error = DocumentToolSupport.InvalidArgument($"'{IdempotencyKeyArgument}' must be at most {CreateRecordTool.IdempotencyKeyMaxLength} characters.", http);
            return false;
        }

        var action = SaveAction;
        if (Present(arguments, ActionArgument, out var actionElement))
        {
            action = actionElement.ValueKind == JsonValueKind.String ? actionElement.GetString()!.Trim() : string.Empty;
            if (action is not (SaveAction or DiscardAction))
            {
                error = DocumentToolSupport.InvalidArgument(fix, http);
                return false;
            }
        }

        var draftId = Guid.TryParse(idElement.GetString()!.Trim(), out var id) && id != Guid.Empty ? id : (Guid?)null;
        var hasFields = Present(arguments, FieldsArgument, out var fieldsElement);
        var hasPicks = Present(arguments, LookupPicksArgument, out var picksElement);
        var hasSaveFile = Present(arguments, SaveFileArgument, out var saveFileElement);
        if (action == DiscardAction)
        {
            if (hasFields || hasPicks || hasSaveFile)
            {
                error = DocumentToolSupport.InvalidArgument($"{DiscardAction} takes only {DraftIdArgument} and {IdempotencyKeyArgument}. {fix}", http);
                return false;
            }

            input = new SaveInput(draftId, Discard: true, [], new Dictionary<string, Guid>(), null, key);
            return true;
        }

        if (!hasFields || fieldsElement.ValueKind != JsonValueKind.Array || fieldsElement.GetArrayLength() > MaxFields
            || fieldsElement.EnumerateArray().Any(f => f.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(f.GetString())))
        {
            error = DocumentToolSupport.InvalidArgument(fix, http);
            return false;
        }

        var picks = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        if (hasPicks)
        {
            if (picksElement.ValueKind != JsonValueKind.Object || picksElement.EnumerateObject().Count() > MaxFields)
            {
                error = DocumentToolSupport.InvalidArgument(fix, http);
                return false;
            }

            foreach (var pick in picksElement.EnumerateObject())
            {
                if (pick.Value.ValueKind != JsonValueKind.String || !Guid.TryParse(pick.Value.GetString(), out var row) || row == Guid.Empty
                    || !picks.TryAdd(pick.Name.Trim(), row))
                {
                    error = DocumentToolSupport.InvalidArgument($"Each value in '{LookupPicksArgument}' must be a row id (a GUID), once per field. {fix}", http);
                    return false;
                }
            }
        }

        bool? saveFile = null;
        if (hasSaveFile)
        {
            if (saveFileElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                error = DocumentToolSupport.InvalidArgument(fix, http);
                return false;
            }

            saveFile = saveFileElement.GetBoolean();
        }

        input = new SaveInput(
            draftId, Discard: false, [.. fieldsElement.EnumerateArray().Select(f => f.GetString()!.Trim())], picks, saveFile, key);
        return true;

        static bool Present(IDictionary<string, JsonElement> args, string name, out JsonElement value) =>
            args.TryGetValue(name, out value) && value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined);
    }

    // ---- what the keys keep -----------------------------------------------------------------------------------------------------

    /// <summary>
    /// <c>structuredContent</c> of a Save: <c>spaarke_get_record_card</c>'s shape (<see cref="GetRecordCardTool.CardBody"/>) for the record after
    /// the save, plus <c>warnings</c> (one fixed user-facing line per file NOT saved, by position: no value, no file name, no code) and the
    /// optional <c>notices</c> (informational lines: a saved file whose indexing is delayed). <c>fields</c> is omitted when the card could not
    /// be read after the save or would not fit 64 KiB (the write stands; the card reads the record itself). ADR-044 bare lowercase GUIDs.
    /// </summary>
    internal sealed record SaveBody(
        string RecordType, string RecordId, string? RowVersion, string? ConsoleLink, IReadOnlyList<RecordToolSupport.CardField>? Fields,
        IReadOnlyList<string> Warnings, IReadOnlyList<string>? Notices = null);

    /// <summary><c>structuredContent</c> of a discard.</summary>
    internal sealed record DiscardBody(string DraftId, bool Discarded);

    /// <summary>
    /// What a proposal's key keeps, for save and discard alike: the fingerprint (the proposal's), the record type, the record id, the changed
    /// field KEYS, the saved-file count, the warnings and the Save's payload fingerprint; or, pending or with an unknown outcome, no id; or
    /// <see cref="Discarded"/>. No field value or file name (ADR-015): a replay reads the card again as the caller.
    /// </summary>
    internal sealed record RetryEntry(
        string Fingerprint, string RecordType, string? RecordId, IReadOnlyList<string> ChangedFields, int FilesSaved, IReadOnlyList<string> Warnings,
        bool OutcomeUnknown, bool IsPending, bool Discarded = false, string? PayloadFingerprint = null, IReadOnlyList<string>? Notices = null)
        : IMcpRetryEntry
    {
        internal static RetryEntry PendingOf(string fingerprint) =>
            new(fingerprint, string.Empty, null, [], 0, [], OutcomeUnknown: false, IsPending: true);

        internal static RetryEntry PendingDiscardOf(string fingerprint) =>
            new(fingerprint, string.Empty, null, [], 0, [], OutcomeUnknown: false, IsPending: true, Discarded: true);

        internal static RetryEntry DiscardedOf(string fingerprint) =>
            new(fingerprint, string.Empty, null, [], 0, [], OutcomeUnknown: false, IsPending: false, Discarded: true);

        internal static RetryEntry UnknownOf(string fingerprint, string recordType) =>
            new(fingerprint, recordType, null, [], 0, [], OutcomeUnknown: true, IsPending: false);
    }
}
